using System.Threading.Channels;
using Jellyfin.Plugin.OpenSearch.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Subscribes to Jellyfin library change events and batches incremental updates into OpenSearch.
/// </summary>
public sealed class LibraryChangeSyncService : IHostedService, IDisposable
{
    private readonly ILibraryManager _libraryManager;
    private readonly IOpenSearchIndexService _indexService;
    private readonly Func<PluginConfiguration> _configAccessor;
    private readonly ILogger<LibraryChangeSyncService> _logger;

    private readonly Channel<(Guid ItemId, bool IsDelete)> _channel =
        Channel.CreateUnbounded<(Guid, bool)>(new UnboundedChannelOptions { SingleReader = true });

    private CancellationTokenSource? _cts;
    private Task? _workerTask;

    public LibraryChangeSyncService(
        ILibraryManager libraryManager,
        IOpenSearchIndexService indexService,
        ILogger<LibraryChangeSyncService> logger)
        : this(libraryManager, indexService, () => Plugin.Instance?.Configuration ?? new PluginConfiguration(), logger)
    {
    }

    internal LibraryChangeSyncService(
        ILibraryManager libraryManager,
        IOpenSearchIndexService indexService,
        Func<PluginConfiguration> configAccessor,
        ILogger<LibraryChangeSyncService> logger)
    {
        _libraryManager = libraryManager;
        _indexService = indexService;
        _configAccessor = configAccessor;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemChanged;
        _libraryManager.ItemUpdated += OnItemChanged;
        _libraryManager.ItemRemoved += OnItemRemoved;

        _cts = new CancellationTokenSource();
        _workerTask = Task.Run(() => ProcessQueueAsync(_cts.Token), CancellationToken.None);

        _logger.LogInformation("OpenSearch real-time library sync service started.");
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;
        _libraryManager.ItemRemoved -= OnItemRemoved;

        _channel.Writer.TryComplete();

        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }

        if (_workerTask is not null)
        {
            try
            {
                await _workerTask.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Graceful shutdown timeout.
            }
        }
    }

    public void Dispose()
    {
        _cts?.Dispose();
    }

    private void OnItemChanged(object? sender, ItemChangeEventArgs e)
    {
        var config = _configAccessor();
        if (!config.Enabled || !config.EnableRealtimeSync || e.Item is null || e.Item.Id == Guid.Empty)
        {
            return;
        }

        _channel.Writer.TryWrite((e.Item.Id, false));
    }

    private void OnItemRemoved(object? sender, ItemChangeEventArgs e)
    {
        var config = _configAccessor();
        if (!config.Enabled || !config.EnableRealtimeSync || e.Item is null || e.Item.Id == Guid.Empty)
        {
            return;
        }

        _channel.Writer.TryWrite((e.Item.Id, true));
    }

    private async Task ProcessQueueAsync(CancellationToken cancellationToken)
    {
        var pending = new Dictionary<Guid, bool>();
        var debounceWindow = TimeSpan.FromMilliseconds(1500);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                // Collect initial burst and debounce subsequent events for 1.5s or up to batch cap.
                var deadline = DateTime.UtcNow + debounceWindow;
                var maxBatch = Math.Clamp(_configAccessor().BulkBatchSize, 50, 1000);

                while (pending.Count < maxBatch)
                {
                    while (_channel.Reader.TryRead(out var ev))
                    {
                        pending[ev.ItemId] = ev.IsDelete;
                        if (pending.Count >= maxBatch)
                        {
                            break;
                        }
                    }

                    var remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero || pending.Count >= maxBatch)
                    {
                        break;
                    }

                    using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    delayCts.CancelAfter(remaining);
                    try
                    {
                        if (!await _channel.Reader.WaitToReadAsync(delayCts.Token).ConfigureAwait(false))
                        {
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                }

                if (pending.Count == 0)
                {
                    continue;
                }

                await FlushBatchAsync(pending, cancellationToken).ConfigureAwait(false);
                pending.Clear();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error while processing OpenSearch real-time sync batch.");
                pending.Clear();

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task FlushBatchAsync(Dictionary<Guid, bool> batch, CancellationToken cancellationToken)
    {
        var upserts = new List<BaseItem>();
        var deletes = new List<Guid>();

        foreach (var (id, isDelete) in batch)
        {
            if (isDelete)
            {
                deletes.Add(id);
                continue;
            }

            var item = _libraryManager.GetItemById(id);
            if (item is null)
            {
                deletes.Add(id);
            }
            else
            {
                upserts.Add(item);
            }
        }

        if (upserts.Count > 0 || deletes.Count > 0)
        {
            await _indexService.SyncBatchAsync(upserts, deletes, cancellationToken).ConfigureAwait(false);
        }
    }
}
