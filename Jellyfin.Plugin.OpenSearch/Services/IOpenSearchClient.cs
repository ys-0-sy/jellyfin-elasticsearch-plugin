using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Models;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Lightweight REST client for OpenSearch operations.
/// </summary>
public interface IOpenSearchClient
{
    Task<OpenSearchClusterInfo> GetClusterInfoAsync(
        PluginConfiguration config,
        CancellationToken cancellationToken,
        string? overrideUrl = null,
        OpenSearchAuthMode? overrideAuthMode = null,
        bool? overrideIgnoreCert = null,
        string? overrideUsername = null,
        string? overridePassword = null,
        string? overrideToken = null);

    Task<OpenSearchIndexStats> GetIndexStatsAsync(PluginConfiguration config, CancellationToken cancellationToken);

    Task<bool> IndexOrAliasExistsAsync(PluginConfiguration config, string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> GetAliasTargetsAsync(PluginConfiguration config, string aliasName, CancellationToken cancellationToken);

    Task CreateIndexAsync(PluginConfiguration config, string physicalIndexName, bool useKuromoji, CancellationToken cancellationToken);

    Task SwapAliasAsync(
        PluginConfiguration config,
        string aliasName,
        string newPhysicalIndexName,
        IReadOnlyList<string> oldPhysicalIndices,
        CancellationToken cancellationToken);

    Task DeleteIndexAsync(PluginConfiguration config, string physicalIndexName, CancellationToken cancellationToken);

    Task RefreshIndexAsync(PluginConfiguration config, string targetIndexOrAlias, CancellationToken cancellationToken);

    Task<OpenSearchBulkResult> BulkIndexAndDeleteAsync(
        PluginConfiguration config,
        string targetIndexOrAlias,
        IReadOnlyList<OpenSearchMediaDocument> upsertDocuments,
        IReadOnlyList<Guid> deleteIds,
        CancellationToken cancellationToken);

    Task<OpenSearchSearchResponse> SearchAsync(
        PluginConfiguration config,
        SearchProviderQuery query,
        CancellationToken cancellationToken);
}
