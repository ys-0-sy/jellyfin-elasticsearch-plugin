using Jellyfin.Plugin.OpenSearch.Search;
using Jellyfin.Plugin.OpenSearch.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.OpenSearch;

/// <summary>
/// Registers OpenSearch plugin services into Jellyfin's dependency injection container.
/// </summary>
public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<ICredentialProvider, CredentialProvider>();
        serviceCollection.AddSingleton<IOpenSearchClient, OpenSearchHttpClient>();
        serviceCollection.AddSingleton<IMediaDocumentMapper, MediaDocumentMapper>();
        serviceCollection.AddSingleton<IOpenSearchIndexService, OpenSearchIndexService>();

        serviceCollection.AddSingleton<OpenSearchSearchProvider>();
        serviceCollection.AddSingleton<ISearchProvider>(sp => sp.GetRequiredService<OpenSearchSearchProvider>());
        serviceCollection.AddSingleton<IExternalSearchProvider>(sp => sp.GetRequiredService<OpenSearchSearchProvider>());

        serviceCollection.AddHostedService<LibraryChangeSyncService>();
    }
}
