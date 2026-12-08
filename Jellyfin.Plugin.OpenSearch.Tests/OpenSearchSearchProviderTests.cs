using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Models;
using Jellyfin.Plugin.OpenSearch.Search;
using Jellyfin.Plugin.OpenSearch.Services;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.OpenSearch.Tests;

public class OpenSearchSearchProviderTests
{
    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class FakeOpenSearchClient : IOpenSearchClient
    {
        public Func<SearchProviderQuery, Task<OpenSearchSearchResponse>>? OnSearch { get; set; }

        public Task<OpenSearchSearchResponse> SearchAsync(PluginConfiguration config, SearchProviderQuery query, CancellationToken cancellationToken)
            => OnSearch!(query);

        public Task<OpenSearchClusterInfo> GetClusterInfoAsync(PluginConfiguration config, CancellationToken cancellationToken, string? overrideUrl = null, OpenSearchAuthMode? overrideAuthMode = null, bool? overrideIgnoreCert = null, string? overrideUsername = null, string? overridePassword = null, string? overrideToken = null)
            => throw new NotImplementedException();

        public Task<OpenSearchIndexStats> GetIndexStatsAsync(PluginConfiguration config, CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task<bool> IndexOrAliasExistsAsync(PluginConfiguration config, string name, CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task<IReadOnlyList<string>> GetAliasTargetsAsync(PluginConfiguration config, string aliasName, CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task CreateIndexAsync(PluginConfiguration config, string physicalIndexName, bool useKuromoji, CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task SwapAliasAsync(PluginConfiguration config, string aliasName, string newPhysicalIndexName, IReadOnlyList<string> oldPhysicalIndices, CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task DeleteIndexAsync(PluginConfiguration config, string physicalIndexName, CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task RefreshIndexAsync(PluginConfiguration config, string targetIndexOrAlias, CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task<OpenSearchBulkResult> BulkIndexAndDeleteAsync(PluginConfiguration config, string targetIndexOrAlias, IReadOnlyList<OpenSearchMediaDocument> upsertDocuments, IReadOnlyList<Guid> deleteIds, CancellationToken cancellationToken)
            => throw new NotImplementedException();
    }

    [Fact]
    public async Task SearchAsync_ReturnsRankedResultsViaBothInterfaces()
    {
        var expectedId = Guid.NewGuid();
        var client = new FakeOpenSearchClient
        {
            OnSearch = _ => Task.FromResult(new OpenSearchSearchResponse([new OpenSearchHit(expectedId, 12.5f)], 1, 2))
        };
        var config = new PluginConfiguration { Enabled = true, OpenSearchUrl = "http://localhost:9200" };
        var provider = new OpenSearchSearchProvider(
            client,
            new CredentialProvider(_ => null),
            () => config,
            new MutableTimeProvider(),
            NullLogger<OpenSearchSearchProvider>.Instance);

        var query = new SearchProviderQuery { SearchTerm = "akira" };
        Assert.True(provider.CanSearch(query));

        var list = await provider.SearchAsync(query, CancellationToken.None);
        Assert.Single(list);
        Assert.Equal(expectedId, list[0].ItemId);
        Assert.Equal(12.5f, list[0].Score);

        var streamed = new List<SearchResult>();
        await foreach (var item in ((IExternalSearchProvider)provider).SearchAsync(query, CancellationToken.None))
        {
            streamed.Add(item);
        }

        Assert.Single(streamed);
        Assert.Equal(expectedId, streamed[0].ItemId);
    }

    [Fact]
    public async Task SearchAsync_OpensCircuitBreakerOnFailureAndRecoversAfterCooldown()
    {
        var time = new MutableTimeProvider();
        var shouldFail = true;
        var expectedId = Guid.NewGuid();

        var client = new FakeOpenSearchClient
        {
            OnSearch = _ => shouldFail
                ? Task.FromException<OpenSearchSearchResponse>(new HttpRequestException("Connection refused"))
                : Task.FromResult(new OpenSearchSearchResponse([new OpenSearchHit(expectedId, 9.0f)], 1, 1))
        };

        var config = new PluginConfiguration
        {
            Enabled = true,
            OpenSearchUrl = "http://localhost:9200",
            CircuitBreakerCooldownSeconds = 30
        };

        var provider = new OpenSearchSearchProvider(
            client,
            new CredentialProvider(_ => null),
            () => config,
            time,
            NullLogger<OpenSearchSearchProvider>.Instance);

        var query = new SearchProviderQuery { SearchTerm = "totoro" };

        // Failure gracefully returns empty and trips circuit breaker.
        var failedResult = await provider.SearchAsync(query, CancellationToken.None);
        Assert.Empty(failedResult);
        Assert.True(provider.IsCircuitOpen);
        Assert.False(provider.CanSearch(query));

        // Still open after 15 seconds.
        time.UtcNow = time.UtcNow.AddSeconds(15);
        Assert.False(provider.CanSearch(query));

        // Recovers after cooldown elapses.
        shouldFail = false;
        time.UtcNow = time.UtcNow.AddSeconds(20);
        Assert.True(provider.CanSearch(query));

        var recovered = await provider.SearchAsync(query, CancellationToken.None);
        Assert.Single(recovered);
        Assert.False(provider.IsCircuitOpen);
    }

    [Fact]
    public void CanSearch_ReturnsFalseWhenAuthCredentialsMissing()
    {
        var config = new PluginConfiguration
        {
            Enabled = true,
            OpenSearchUrl = "https://opensearch.local:9200",
            AuthMode = OpenSearchAuthMode.Basic
        };

        var provider = new OpenSearchSearchProvider(
            new FakeOpenSearchClient(),
            new CredentialProvider(_ => null),
            () => config,
            new MutableTimeProvider(),
            NullLogger<OpenSearchSearchProvider>.Instance);

        Assert.False(provider.CanSearch(new SearchProviderQuery { SearchTerm = "test" }));
    }
}
