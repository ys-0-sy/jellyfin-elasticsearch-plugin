using System.Diagnostics;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Manages full (zero-downtime alias swap) and incremental indexing of Jellyfin items into OpenSearch.
/// </summary>
public sealed class OpenSearchIndexService : IOpenSearchIndexService, IDisposable
{
    private static readonly BaseItemKind[] IndexableItemKinds =
    [
        BaseItemKind.Movie,
        BaseItemKind.Series,
        BaseItemKind.Season,
        BaseItemKind.Episode,
        BaseItemKind.Audio,
        BaseItemKind.MusicAlbum,
        BaseItemKind.MusicArtist,
        BaseItemKind.MusicVideo,
        BaseItemKind.BoxSet,
        BaseItemKind.Playlist,
        BaseItemKind.Book,
        BaseItemKind.AudioBook,
        BaseItemKind.Video,
        BaseItemKind.Photo,
        BaseItemKind.PhotoAlbum,
        BaseItemKind.Person,
        BaseItemKind.Channel,
        BaseItemKind.LiveTvChannel,
        BaseItemKind.LiveTvProgram,
        BaseItemKind.Program,
        BaseItemKind.Recording,
        BaseItemKind.Trailer
    ];

    private readonly ILibraryManager _libraryManager;
    private readonly IOpenSearchClient _client;
    private readonly IMediaDocumentMapper _mapper;
    private readonly Func<PluginConfiguration> _configAccessor;
    private readonly ILogger<OpenSearchIndexService> _logger;
    private readonly SemaphoreSlim _reindexLock = new(1, 1);

    private volatile bool _isReindexing;
    private double _reindexProgress;
    private DateTime? _lastReindexUtc;

    public OpenSearchIndexService(
        ILibraryManager libraryManager,
        IOpenSearchClient client,
        IMediaDocumentMapper mapper,
        ILogger<OpenSearchIndexService> logger)
        : this(libraryManager, client, mapper, () => Plugin.Instance?.Configuration ?? new PluginConfiguration(), logger)
    {
    }

    internal OpenSearchIndexService(
        ILibraryManager libraryManager,
        IOpenSearchClient client,
        IMediaDocumentMapper mapper,
        Func<PluginConfiguration> configAccessor,
        ILogger<OpenSearchIndexService> logger)
    {
        _libraryManager = libraryManager;
        _client = client;
        _mapper = mapper;
        _configAccessor = configAccessor;
        _logger = logger;
    }

    public bool IsReindexing => _isReindexing;

    public double ReindexProgress => Volatile.Read(ref _reindexProgress);

    public DateTime? LastReindexUtc => _lastReindexUtc;

    public async Task<ReindexSummary> ReindexAllAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!await _reindexLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("An OpenSearch reindex operation is already in progress.");
        }

        var sw = Stopwatch.StartNew();
        _isReindexing = true;
        Volatile.Write(ref _reindexProgress, 0);
        progress?.Report(0);

        string? createdPhysicalIndex = null;

        try
        {
            var config = _configAccessor();
            var aliasName = OpenSearchHttpClient.SanitizeIndexName(config.IndexName);
            var batchSize = Math.Clamp(config.BulkBatchSize, 50, 5000);
            var useKuromoji = await ResolveUseKuromojiAsync(config, cancellationToken).ConfigureAwait(false);

            string targetWriteIndex;
            IReadOnlyList<string> oldAliasTargets = [];
            bool existingWasDirectIndex = false;

            if (config.AnalyzerMode == OpenSearchAnalyzerMode.Custom)
            {
                targetWriteIndex = aliasName;
                _logger.LogInformation("Reindexing into user-managed custom OpenSearch index '{Index}'.", targetWriteIndex);
            }
            else if (config.UseZeroDowntimeReindex)
            {
                oldAliasTargets = await _client.GetAliasTargetsAsync(config, aliasName, cancellationToken).ConfigureAwait(false);
                if (oldAliasTargets.Count == 0)
                {
                    existingWasDirectIndex = await _client.IndexOrAliasExistsAsync(config, aliasName, cancellationToken).ConfigureAwait(false);
                }

                targetWriteIndex = $"{aliasName}-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
                _logger.LogInformation(
                    "Creating new OpenSearch backing index '{Index}' (kuromoji={Kuromoji}) for zero-downtime swap of alias '{Alias}'.",
                    targetWriteIndex,
                    useKuromoji,
                    aliasName);

                await _client.CreateIndexAsync(config, targetWriteIndex, useKuromoji, cancellationToken).ConfigureAwait(false);
                createdPhysicalIndex = targetWriteIndex;
            }
            else
            {
                targetWriteIndex = aliasName;
                var exists = await _client.IndexOrAliasExistsAsync(config, targetWriteIndex, cancellationToken).ConfigureAwait(false);
                if (!exists)
                {
                    await _client.CreateIndexAsync(config, targetWriteIndex, useKuromoji, cancellationToken).ConfigureAwait(false);
                }
            }

            var totalIndexed = 0;
            var totalFailed = 0;

            var countQuery = BuildBaseQuery(config, startIndex: 0, limit: 0);
            countQuery.EnableTotalRecordCount = true;
            var totalEstimate = Math.Max(0, _libraryManager.GetItemsResult(countQuery).TotalRecordCount);

            var startIndex = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var pageQuery = BuildBaseQuery(config, startIndex, batchSize);
                pageQuery.EnableTotalRecordCount = false;
                var items = _libraryManager.GetItemList(pageQuery);
                if (items.Count == 0)
                {
                    break;
                }

                var docs = MapBatch(items, config);
                if (docs.Count > 0)
                {
                    var bulk = await _client.BulkIndexAndDeleteAsync(
                        config,
                        targetWriteIndex,
                        docs,
                        [],
                        cancellationToken).ConfigureAwait(false);

                    totalIndexed += bulk.IndexedCount;
                    totalFailed += bulk.FailedCount;

                    if (bulk.FailedCount > 0)
                    {
                        _logger.LogWarning(
                            "OpenSearch bulk batch had {Failed} failures (first error: {Error}).",
                            bulk.FailedCount,
                            bulk.FirstError);
                    }
                }

                startIndex += items.Count;

                var pct = totalEstimate > 0
                    ? Math.Min(95.0, (double)startIndex / totalEstimate * 95.0)
                    : 50.0;
                Volatile.Write(ref _reindexProgress, pct);
                progress?.Report(pct);

                if (items.Count < batchSize)
                {
                    break;
                }
            }

            await _client.RefreshIndexAsync(config, targetWriteIndex, cancellationToken).ConfigureAwait(false);

            if (config.AnalyzerMode != OpenSearchAnalyzerMode.Custom && config.UseZeroDowntimeReindex)
            {
                if (existingWasDirectIndex)
                {
                    _logger.LogInformation("Replacing legacy direct index '{Index}' with alias pointing to '{NewIndex}'.", aliasName, targetWriteIndex);
                    await _client.DeleteIndexAsync(config, aliasName, cancellationToken).ConfigureAwait(false);
                }

                await _client.SwapAliasAsync(config, aliasName, targetWriteIndex, oldAliasTargets, cancellationToken).ConfigureAwait(false);
                createdPhysicalIndex = null; // Swap succeeded; keep new index.

                foreach (var oldIndex in oldAliasTargets)
                {
                    if (!string.Equals(oldIndex, targetWriteIndex, StringComparison.Ordinal))
                    {
                        try
                        {
                            await _client.DeleteIndexAsync(config, oldIndex, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Failed to delete superseded OpenSearch index '{OldIndex}'.", oldIndex);
                        }
                    }
                }
            }

            _lastReindexUtc = DateTime.UtcNow;
            Volatile.Write(ref _reindexProgress, 100.0);
            progress?.Report(100.0);
            sw.Stop();

            _logger.LogInformation(
                "OpenSearch reindex completed: indexed={Indexed}, failed={Failed}, index={Index}, elapsed={ElapsedMs}ms.",
                totalIndexed,
                totalFailed,
                targetWriteIndex,
                sw.ElapsedMilliseconds);

            return new ReindexSummary(totalIndexed, totalFailed, targetWriteIndex, useKuromoji, sw.Elapsed);
        }
        catch
        {
            if (createdPhysicalIndex is not null)
            {
                try
                {
                    var config = _configAccessor();
                    await _client.DeleteIndexAsync(config, createdPhysicalIndex, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception cleanupEx)
                {
                    _logger.LogWarning(cleanupEx, "Failed to clean up aborted OpenSearch index '{Index}'.", createdPhysicalIndex);
                }
            }

            throw;
        }
        finally
        {
            _isReindexing = false;
            _reindexLock.Release();
        }
    }

    public async Task SyncBatchAsync(
        IReadOnlyList<BaseItem> upserts,
        IReadOnlyList<Guid> deletes,
        CancellationToken cancellationToken)
    {
        var config = _configAccessor();
        if (!config.Enabled)
        {
            return;
        }

        var aliasName = OpenSearchHttpClient.SanitizeIndexName(config.IndexName);
        var docs = MapBatch(upserts, config);
        if (docs.Count == 0 && deletes.Count == 0)
        {
            return;
        }

        if (config.AnalyzerMode != OpenSearchAnalyzerMode.Custom)
        {
            var exists = await _client.IndexOrAliasExistsAsync(config, aliasName, cancellationToken).ConfigureAwait(false);
            if (!exists)
            {
                var useKuromoji = await ResolveUseKuromojiAsync(config, cancellationToken).ConfigureAwait(false);
                if (config.UseZeroDowntimeReindex)
                {
                    var initialIndex = $"{aliasName}-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
                    await _client.CreateIndexAsync(config, initialIndex, useKuromoji, cancellationToken).ConfigureAwait(false);
                    await _client.SwapAliasAsync(config, aliasName, initialIndex, [], cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _client.CreateIndexAsync(config, aliasName, useKuromoji, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        var result = await _client.BulkIndexAndDeleteAsync(config, aliasName, docs, deletes, cancellationToken).ConfigureAwait(false);
        if (result.FailedCount > 0)
        {
            _logger.LogWarning(
                "Incremental OpenSearch sync completed with {Failed} failures (indexed={Indexed}, deleted={Deleted}, error={Error}).",
                result.FailedCount,
                result.IndexedCount,
                result.DeletedCount,
                result.FirstError);
        }
        else
        {
            _logger.LogDebug(
                "Incremental OpenSearch sync succeeded (indexed={Indexed}, deleted={Deleted}).",
                result.IndexedCount,
                result.DeletedCount);
        }
    }

    public void Dispose()
    {
        _reindexLock.Dispose();
    }

    private async Task<bool> ResolveUseKuromojiAsync(PluginConfiguration config, CancellationToken cancellationToken)
    {
        switch (config.AnalyzerMode)
        {
            case OpenSearchAnalyzerMode.Kuromoji:
                return true;

            case OpenSearchAnalyzerMode.StandardWithNgram:
            case OpenSearchAnalyzerMode.Custom:
                return false;

            case OpenSearchAnalyzerMode.Auto:
            default:
                var info = await _client.GetClusterInfoAsync(config, cancellationToken).ConfigureAwait(false);
                return info.Connected && info.HasKuromojiPlugin;
        }
    }

    private IReadOnlyList<OpenSearchMediaDocument> MapBatch(IReadOnlyList<BaseItem> items, PluginConfiguration config)
    {
        var eligible = new List<BaseItem>(items.Count);
        foreach (var item in items)
        {
            if (_mapper.ShouldIndex(item, config))
            {
                eligible.Add(item);
            }
        }

        if (eligible.Count == 0)
        {
            return [];
        }

        IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>>? peopleLookup = null;
        if (config.IndexPeople)
        {
            try
            {
                var ids = eligible.Select(i => i.Id).ToList();
                peopleLookup = _libraryManager.GetPeopleByItems(ids);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Batch GetPeopleByItems failed; falling back to per-item mapping.");
            }
        }

        var docs = new List<OpenSearchMediaDocument>(eligible.Count);
        foreach (var item in eligible)
        {
            IReadOnlyList<string> peopleNames = [];
            if (config.IndexPeople && peopleLookup is not null && peopleLookup.TryGetValue(item.Id, out var peopleList))
            {
                peopleNames = peopleList
                    .Select(p => p.Name?.Trim())
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Cast<string>()
                    .ToList();
            }

            docs.Add(_mapper.Map(item, config.IndexPeople ? peopleNames : []));
        }

        return docs;
    }

    private static InternalItemsQuery BuildBaseQuery(PluginConfiguration config, int startIndex, int limit)
    {
        return new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = IndexableItemKinds,
            IsVirtualItem = config.IndexVirtualItems ? null : false,
            StartIndex = startIndex,
            Limit = limit
        };
    }
}
