using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Models;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Converts Jellyfin <see cref="BaseItem"/> instances into OpenSearch documents.
/// </summary>
public interface IMediaDocumentMapper
{
    bool ShouldIndex(BaseItem item, PluginConfiguration config);

    OpenSearchMediaDocument Map(BaseItem item, IReadOnlyList<string>? preloadedPeople = null);
}
