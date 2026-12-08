using Jellyfin.Plugin.OpenSearch.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.OpenSearch;

/// <summary>
/// Jellyfin OpenSearch search enhancement plugin entrypoint.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public const string PluginGuidString = "e3f5b19c-4c72-4a91-9b18-8c2d6e4f7a31";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "OpenSearch";

    public override Guid Id => Guid.Parse(PluginGuidString);

    public override string Description =>
        "Offloads Jellyfin library search to OpenSearch for fast full-text, fuzzy, and multilingual (Japanese/CJK) search.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html"
            }
        ];
    }
}
