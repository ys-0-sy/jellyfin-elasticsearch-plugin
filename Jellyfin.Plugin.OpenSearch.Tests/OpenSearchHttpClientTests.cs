using System.Net;
using System.Text;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Models;
using Jellyfin.Plugin.OpenSearch.Services;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.OpenSearch.Tests;

public class OpenSearchHttpClientTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _responder;

        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string?> RequestBodies { get; } = [];

        public StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            string? body = null;
            if (request.Content is not null)
            {
                body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }

            RequestBodies.Add(body);
            return await _responder(request).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task GetClusterInfoAsync_SendsBasicAuthAndDetectsKuromoji()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            Assert.Equal("Basic", req.Headers.Authorization?.Scheme);
            if (req.RequestUri!.AbsolutePath == "/")
            {
                return Task.FromResult(JsonResponse("""{"cluster_name":"jf-cluster","version":{"number":"2.18.0","distribution":"opensearch"}}"""));
            }

            if (req.RequestUri.AbsolutePath == "/_cat/plugins")
            {
                return Task.FromResult(JsonResponse("""[{"component":"analysis-kuromoji"}]"""));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var creds = new CredentialProvider(_ => null);
        creds.SetRuntimeCredentials("fake-test-user", "FAKE-TEST-PASSWORD-NOT-REAL", null);
        var client = new OpenSearchHttpClient(creds, NullLogger<OpenSearchHttpClient>.Instance, handler);
        var config = new PluginConfiguration
        {
            OpenSearchUrl = "https://opensearch.local:9200",
            AuthMode = OpenSearchAuthMode.Basic
        };

        var info = await client.GetClusterInfoAsync(config, CancellationToken.None);

        Assert.True(info.Connected);
        Assert.Equal("jf-cluster", info.ClusterName);
        Assert.Equal("2.18.0", info.Version);
        Assert.True(info.HasKuromojiPlugin);
    }

    [Fact]
    public async Task SearchAsync_ParsesHitsAndScores()
    {
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var handler = new StubHttpMessageHandler(req =>
        {
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("/jellyfin-items/_search", req.RequestUri!.AbsolutePath);
            Assert.Equal("ApiKey", req.Headers.Authorization?.Scheme);
            Assert.Equal("FAKE-TEST-APIKEY-NOT-REAL", req.Headers.Authorization?.Parameter);

            var payload = $$"""
            {
              "took": 4,
              "hits": {
                "total": { "value": 2, "relation": "eq" },
                "hits": [
                  { "_id": "{{id1:D}}", "_score": 42.5 },
                  { "_id": "{{id2:D}}", "_score": 18.25 }
                ]
              }
            }
            """;
            return Task.FromResult(JsonResponse(payload));
        });

        var creds = new CredentialProvider(_ => null);
        creds.SetRuntimeCredentials(null, null, "FAKE-TEST-APIKEY-NOT-REAL");
        var client = new OpenSearchHttpClient(creds, NullLogger<OpenSearchHttpClient>.Instance, handler);
        var config = new PluginConfiguration
        {
            OpenSearchUrl = "http://localhost:9200",
            IndexName = "jellyfin-items",
            AuthMode = OpenSearchAuthMode.ApiKey
        };

        var res = await client.SearchAsync(config, new SearchProviderQuery { SearchTerm = "ghibli" }, CancellationToken.None);

        Assert.Equal(4, res.TookMs);
        Assert.Equal(2, res.TotalHits);
        Assert.Equal(2, res.Hits.Count);
        Assert.Equal(id1, res.Hits[0].ItemId);
        Assert.Equal(42.5f, res.Hits[0].Score);
        Assert.Equal(id2, res.Hits[1].ItemId);
    }

    [Fact]
    public async Task BulkIndexAndDeleteAsync_BuildsValidNdjsonPayload()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            Assert.Equal("/jellyfin-items/_bulk", req.RequestUri!.AbsolutePath);
            Assert.Equal("application/x-ndjson", req.Content!.Headers.ContentType?.MediaType);
            return Task.FromResult(JsonResponse("""{"took":3,"errors":false,"items":[]}"""));
        });

        var creds = new CredentialProvider(_ => null);
        var client = new OpenSearchHttpClient(creds, NullLogger<OpenSearchHttpClient>.Instance, handler);
        var config = new PluginConfiguration { OpenSearchUrl = "http://localhost:9200" };

        var docId = Guid.NewGuid();
        var deleteId = Guid.NewGuid();
        var docs = new[]
        {
            new OpenSearchMediaDocument
            {
                Id = docId.ToString("D"),
                Name = "君の名は。",
                ItemType = "Movie",
                MediaType = "Video"
            }
        };

        var result = await client.BulkIndexAndDeleteAsync(config, "jellyfin-items", docs, [deleteId], CancellationToken.None);

        Assert.Equal(1, result.IndexedCount);
        Assert.Equal(1, result.DeletedCount);
        Assert.Equal(0, result.FailedCount);

        var body = handler.RequestBodies[0]!;
        Assert.EndsWith("\n", body, StringComparison.Ordinal);
        var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Contains(docId.ToString("D"), lines[0]);
        Assert.Contains("君の名は。", lines[1]);
        Assert.Contains(deleteId.ToString("D"), lines[2]);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
}
