namespace Jellyfin.Plugin.OpenSearch.Models;

/// <summary>
/// A single hit returned by OpenSearch search execution.
/// </summary>
public sealed record OpenSearchHit(Guid ItemId, float Score);

/// <summary>
/// Response wrapper for an OpenSearch search call.
/// </summary>
public sealed record OpenSearchSearchResponse(
    IReadOnlyList<OpenSearchHit> Hits,
    long TotalHits,
    long TookMs);

/// <summary>
/// Result of a cluster/connection health check.
/// </summary>
public sealed record OpenSearchClusterInfo(
    bool Connected,
    string? ClusterName,
    string? Version,
    string? Distribution,
    bool HasKuromojiPlugin,
    string? ErrorMessage);

/// <summary>
/// Statistics about the target OpenSearch index.
/// </summary>
public sealed record OpenSearchIndexStats(
    bool Exists,
    string IndexName,
    string? BackingIndexName,
    long DocumentCount,
    long StoreSizeBytes);

/// <summary>
/// Result of a bulk indexing call.
/// </summary>
public sealed record OpenSearchBulkResult(
    int IndexedCount,
    int DeletedCount,
    int FailedCount,
    string? FirstError);
