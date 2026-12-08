using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Summary of a completed full reindex operation.
/// </summary>
public sealed record ReindexSummary(
    int IndexedCount,
    int FailedCount,
    string TargetIndexName,
    bool UsedKuromoji,
    TimeSpan Elapsed);

/// <summary>
/// Coordinates full and incremental indexing of Jellyfin library items into OpenSearch.
/// </summary>
public interface IOpenSearchIndexService
{
    bool IsReindexing { get; }

    double ReindexProgress { get; }

    DateTime? LastReindexUtc { get; }

    Task<ReindexSummary> ReindexAllAsync(IProgress<double>? progress, CancellationToken cancellationToken);

    Task SyncBatchAsync(
        IReadOnlyList<BaseItem> upserts,
        IReadOnlyList<Guid> deletes,
        CancellationToken cancellationToken);
}
