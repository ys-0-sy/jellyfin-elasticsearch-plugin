using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Models;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Zero-dependency HTTP+JSON client for OpenSearch 2.x/3.x REST APIs.
/// </summary>
public sealed class OpenSearchHttpClient : IOpenSearchClient, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ICredentialProvider _credentialProvider;
    private readonly ILogger<OpenSearchHttpClient> _logger;
    private readonly HttpClient _standardClient;
    private readonly HttpClient _insecureClient;
    private readonly bool _ownsClients;

    public OpenSearchHttpClient(
        ICredentialProvider credentialProvider,
        ILogger<OpenSearchHttpClient> logger)
    {
        _credentialProvider = credentialProvider;
        _logger = logger;
        _ownsClients = true;

        _standardClient = CreateHttpClient(ignoreCertErrors: false);
        _insecureClient = CreateHttpClient(ignoreCertErrors: true);
    }

    internal OpenSearchHttpClient(
        ICredentialProvider credentialProvider,
        ILogger<OpenSearchHttpClient> logger,
        HttpMessageHandler handler)
    {
        _credentialProvider = credentialProvider;
        _logger = logger;
        _ownsClients = false;

        var client = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromMinutes(2)
        };
        _standardClient = client;
        _insecureClient = client;
    }

    public async Task<OpenSearchClusterInfo> GetClusterInfoAsync(
        PluginConfiguration config,
        CancellationToken cancellationToken,
        string? overrideUrl = null,
        OpenSearchAuthMode? overrideAuthMode = null,
        bool? overrideIgnoreCert = null,
        string? overrideUsername = null,
        string? overridePassword = null,
        string? overrideToken = null)
    {
        try
        {
            var baseUrl = NormalizeBaseUrl(overrideUrl ?? config.OpenSearchUrl);
            var ignoreCert = overrideIgnoreCert ?? config.IgnoreCertificateErrors;
            var creds = _credentialProvider.Resolve(
                config,
                overrideAuthMode,
                overrideUsername,
                overridePassword,
                overrideToken);

            using var request = CreateRequest(HttpMethod.Get, baseUrl, "/", creds);
            using var cts = CreateLinkedTimeout(cancellationToken, TimeSpan.FromSeconds(10));
            using var response = await GetClient(ignoreCert).SendAsync(request, cts.Token).ConfigureAwait(false);

            var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new OpenSearchClusterInfo(
                    Connected: false,
                    ClusterName: null,
                    Version: null,
                    Distribution: null,
                    HasKuromojiPlugin: false,
                    ErrorMessage: $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {Truncate(body, 250)}");
            }

            string? clusterName = null;
            string? version = null;
            string? distribution = null;

            using (var doc = JsonDocument.Parse(body))
            {
                if (doc.RootElement.TryGetProperty("cluster_name", out var clusterProp))
                {
                    clusterName = clusterProp.GetString();
                }

                if (doc.RootElement.TryGetProperty("version", out var versionObj) && versionObj.ValueKind == JsonValueKind.Object)
                {
                    if (versionObj.TryGetProperty("number", out var numberProp))
                    {
                        version = numberProp.GetString();
                    }

                    if (versionObj.TryGetProperty("distribution", out var distProp))
                    {
                        distribution = distProp.GetString();
                    }
                }
            }

            var hasKuromoji = await DetectKuromojiPluginAsync(baseUrl, ignoreCert, creds, cts.Token).ConfigureAwait(false);

            return new OpenSearchClusterInfo(
                Connected: true,
                ClusterName: clusterName,
                Version: version,
                Distribution: distribution,
                HasKuromojiPlugin: hasKuromoji,
                ErrorMessage: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new OpenSearchClusterInfo(
                Connected: false,
                ClusterName: null,
                Version: null,
                Distribution: null,
                HasKuromojiPlugin: false,
                ErrorMessage: ex.Message);
        }
    }

    public async Task<OpenSearchIndexStats> GetIndexStatsAsync(PluginConfiguration config, CancellationToken cancellationToken)
    {
        var indexName = SanitizeIndexName(config.IndexName);
        var baseUrl = NormalizeBaseUrl(config.OpenSearchUrl);
        var creds = _credentialProvider.Resolve(config);
        var client = GetClient(config.IgnoreCertificateErrors);

        using var cts = CreateLinkedTimeout(cancellationToken, TimeSpan.FromSeconds(10));
        var escaped = Uri.EscapeDataString(indexName);

        using var statsReq = CreateRequest(HttpMethod.Get, baseUrl, $"/{escaped}/_stats/docs,store", creds);
        using var statsResp = await client.SendAsync(statsReq, cts.Token).ConfigureAwait(false);

        if (statsResp.StatusCode == HttpStatusCode.NotFound)
        {
            return new OpenSearchIndexStats(false, indexName, null, 0, 0);
        }

        await EnsureSuccessAsync(statsResp, cts.Token).ConfigureAwait(false);
        var json = await statsResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

        long docCount = 0;
        long storeSize = 0;
        string? backingIndex = null;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("_all", out var allObj) &&
            allObj.TryGetProperty("primaries", out var primaries))
        {
            if (primaries.TryGetProperty("docs", out var docs) &&
                docs.TryGetProperty("count", out var countProp))
            {
                docCount = countProp.GetInt64();
            }

            if (primaries.TryGetProperty("store", out var store) &&
                store.TryGetProperty("size_in_bytes", out var sizeProp))
            {
                storeSize = sizeProp.GetInt64();
            }
        }

        if (doc.RootElement.TryGetProperty("indices", out var indicesObj) &&
            indicesObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in indicesObj.EnumerateObject())
            {
                backingIndex = prop.Name;
                break;
            }
        }

        return new OpenSearchIndexStats(true, indexName, backingIndex ?? indexName, docCount, storeSize);
    }

    public async Task<bool> IndexOrAliasExistsAsync(PluginConfiguration config, string name, CancellationToken cancellationToken)
    {
        var baseUrl = NormalizeBaseUrl(config.OpenSearchUrl);
        var creds = _credentialProvider.Resolve(config);
        using var request = CreateRequest(HttpMethod.Head, baseUrl, $"/{Uri.EscapeDataString(name)}", creds);
        using var response = await GetClient(config.IgnoreCertificateErrors).SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<string>> GetAliasTargetsAsync(PluginConfiguration config, string aliasName, CancellationToken cancellationToken)
    {
        var baseUrl = NormalizeBaseUrl(config.OpenSearchUrl);
        var creds = _credentialProvider.Resolve(config);
        using var request = CreateRequest(HttpMethod.Get, baseUrl, $"/_alias/{Uri.EscapeDataString(aliasName)}", creds);
        using var response = await GetClient(config.IgnoreCertificateErrors).SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var result = new List<string>();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.TryGetProperty("aliases", out var aliases) &&
                aliases.ValueKind == JsonValueKind.Object &&
                aliases.TryGetProperty(aliasName, out _))
            {
                result.Add(prop.Name);
            }
        }

        return result;
    }

    public async Task CreateIndexAsync(PluginConfiguration config, string physicalIndexName, bool useKuromoji, CancellationToken cancellationToken)
    {
        var baseUrl = NormalizeBaseUrl(config.OpenSearchUrl);
        var creds = _credentialProvider.Resolve(config);
        var payload = OpenSearchIndexDefinition.BuildIndexPayload(config, useKuromoji);

        using var request = CreateJsonRequest(HttpMethod.Put, baseUrl, $"/{Uri.EscapeDataString(physicalIndexName)}", payload.ToJsonString(), creds);
        using var response = await GetClient(config.IgnoreCertificateErrors).SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task SwapAliasAsync(
        PluginConfiguration config,
        string aliasName,
        string newPhysicalIndexName,
        IReadOnlyList<string> oldPhysicalIndices,
        CancellationToken cancellationToken)
    {
        var actions = new JsonArray();
        foreach (var oldIndex in oldPhysicalIndices)
        {
            if (!string.Equals(oldIndex, newPhysicalIndexName, StringComparison.Ordinal))
            {
                actions.Add(new JsonObject
                {
                    ["remove"] = new JsonObject
                    {
                        ["index"] = oldIndex,
                        ["alias"] = aliasName
                    }
                });
            }
        }

        actions.Add(new JsonObject
        {
            ["add"] = new JsonObject
            {
                ["index"] = newPhysicalIndexName,
                ["alias"] = aliasName,
                ["is_write_index"] = true
            }
        });

        var payload = new JsonObject { ["actions"] = actions };

        var baseUrl = NormalizeBaseUrl(config.OpenSearchUrl);
        var creds = _credentialProvider.Resolve(config);
        using var request = CreateJsonRequest(HttpMethod.Post, baseUrl, "/_aliases", payload.ToJsonString(), creds);
        using var response = await GetClient(config.IgnoreCertificateErrors).SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteIndexAsync(PluginConfiguration config, string physicalIndexName, CancellationToken cancellationToken)
    {
        var baseUrl = NormalizeBaseUrl(config.OpenSearchUrl);
        var creds = _credentialProvider.Resolve(config);
        using var request = CreateRequest(HttpMethod.Delete, baseUrl, $"/{Uri.EscapeDataString(physicalIndexName)}", creds);
        using var response = await GetClient(config.IgnoreCertificateErrors).SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task RefreshIndexAsync(PluginConfiguration config, string targetIndexOrAlias, CancellationToken cancellationToken)
    {
        var baseUrl = NormalizeBaseUrl(config.OpenSearchUrl);
        var creds = _credentialProvider.Resolve(config);
        using var request = CreateRequest(HttpMethod.Post, baseUrl, $"/{Uri.EscapeDataString(targetIndexOrAlias)}/_refresh", creds);
        using var response = await GetClient(config.IgnoreCertificateErrors).SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OpenSearchBulkResult> BulkIndexAndDeleteAsync(
        PluginConfiguration config,
        string targetIndexOrAlias,
        IReadOnlyList<OpenSearchMediaDocument> upsertDocuments,
        IReadOnlyList<Guid> deleteIds,
        CancellationToken cancellationToken)
    {
        if (upsertDocuments.Count == 0 && deleteIds.Count == 0)
        {
            return new OpenSearchBulkResult(0, 0, 0, null);
        }

        var sb = new StringBuilder((upsertDocuments.Count * 512) + (deleteIds.Count * 64));

        foreach (var doc in upsertDocuments)
        {
            sb.Append("{\"index\":{\"_id\":");
            sb.Append(JsonSerializer.Serialize(doc.Id));
            sb.Append("}}\n");
            sb.Append(JsonSerializer.Serialize(doc, SerializerOptions));
            sb.Append('\n');
        }

        foreach (var id in deleteIds)
        {
            sb.Append("{\"delete\":{\"_id\":");
            sb.Append(JsonSerializer.Serialize(id.ToString("D")));
            sb.Append("}}\n");
        }

        var baseUrl = NormalizeBaseUrl(config.OpenSearchUrl);
        var creds = _credentialProvider.Resolve(config);
        using var request = CreateRequest(HttpMethod.Post, baseUrl, $"/{Uri.EscapeDataString(targetIndexOrAlias)}/_bulk", creds);
        request.Content = new StringContent(sb.ToString(), Encoding.UTF8, "application/x-ndjson");

        using var response = await GetClient(config.IgnoreCertificateErrors).SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseBulkResponse(body, upsertDocuments.Count, deleteIds.Count);
    }

    public async Task<OpenSearchSearchResponse> SearchAsync(
        PluginConfiguration config,
        SearchProviderQuery query,
        CancellationToken cancellationToken)
    {
        var indexName = SanitizeIndexName(config.IndexName);
        var baseUrl = NormalizeBaseUrl(config.OpenSearchUrl);
        var creds = _credentialProvider.Resolve(config);
        var payload = OpenSearchQueryBuilder.BuildSearchPayload(query, config);

        var timeoutMs = Math.Clamp(config.SearchTimeoutMs, 200, 30000);
        // Allow slight network buffer over the OpenSearch-side query timeout.
        using var cts = CreateLinkedTimeout(cancellationToken, TimeSpan.FromMilliseconds(timeoutMs + 1000));

        using var request = CreateJsonRequest(
            HttpMethod.Post,
            baseUrl,
            $"/{Uri.EscapeDataString(indexName)}/_search",
            payload.ToJsonString(SerializerOptions),
            creds);

        using var response = await GetClient(config.IgnoreCertificateErrors).SendAsync(request, cts.Token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cts.Token).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        return ParseSearchResponse(body);
    }

    public void Dispose()
    {
        if (_ownsClients)
        {
            _standardClient.Dispose();
            _insecureClient.Dispose();
        }
    }

    private async Task<bool> DetectKuromojiPluginAsync(
        string baseUrl,
        bool ignoreCert,
        ResolvedCredentials creds,
        CancellationToken cancellationToken)
    {
        try
        {
            using var req = CreateRequest(HttpMethod.Get, baseUrl, "/_cat/plugins?format=json&h=component", creds);
            using var resp = await GetClient(ignoreCert).SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return false;
            }

            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (entry.TryGetProperty("component", out var comp))
                {
                    var value = comp.GetString();
                    if (!string.IsNullOrEmpty(value) &&
                        value.Contains("kuromoji", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not inspect OpenSearch plugins; falling back to standard analyzer detection.");
            return false;
        }
    }

    private static OpenSearchBulkResult ParseBulkResponse(string json, int requestedUpserts, int requestedDeletes)
    {
        using var doc = JsonDocument.Parse(json);
        var hasErrors = doc.RootElement.TryGetProperty("errors", out var errorsProp) && errorsProp.GetBoolean();
        if (!hasErrors)
        {
            return new OpenSearchBulkResult(requestedUpserts, requestedDeletes, 0, null);
        }

        int indexed = 0;
        int deleted = 0;
        int failed = 0;
        string? firstError = null;

        if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("index", out var indexOp))
                {
                    if (IsBulkOpSuccess(indexOp, out var err))
                    {
                        indexed++;
                    }
                    else
                    {
                        failed++;
                        firstError ??= err;
                    }
                }
                else if (item.TryGetProperty("delete", out var deleteOp))
                {
                    // Treating 404 on delete as non-fatal success.
                    var status = deleteOp.TryGetProperty("status", out var st) ? st.GetInt32() : 500;
                    if (status is >= 200 and < 300 || status == 404)
                    {
                        deleted++;
                    }
                    else
                    {
                        failed++;
                        firstError ??= ExtractBulkError(deleteOp);
                    }
                }
            }
        }

        return new OpenSearchBulkResult(indexed, deleted, failed, firstError);
    }

    private static bool IsBulkOpSuccess(JsonElement op, out string? error)
    {
        var status = op.TryGetProperty("status", out var st) ? st.GetInt32() : 500;
        if (status is >= 200 and < 300)
        {
            error = null;
            return true;
        }

        error = ExtractBulkError(op);
        return false;
    }

    private static string ExtractBulkError(JsonElement op)
    {
        if (op.TryGetProperty("error", out var err))
        {
            return Truncate(err.ToString(), 250);
        }

        return "Unknown OpenSearch bulk error";
    }

    private static OpenSearchSearchResponse ParseSearchResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        long tookMs = root.TryGetProperty("took", out var tookProp) ? tookProp.GetInt64() : 0;
        long totalHits = 0;
        var hits = new List<OpenSearchHit>();

        if (root.TryGetProperty("hits", out var hitsWrapper) && hitsWrapper.ValueKind == JsonValueKind.Object)
        {
            if (hitsWrapper.TryGetProperty("total", out var totalProp))
            {
                if (totalProp.ValueKind == JsonValueKind.Object &&
                    totalProp.TryGetProperty("value", out var valueProp))
                {
                    totalHits = valueProp.GetInt64();
                }
                else if (totalProp.ValueKind == JsonValueKind.Number)
                {
                    totalHits = totalProp.GetInt64();
                }
            }

            if (hitsWrapper.TryGetProperty("hits", out var hitsArray) && hitsArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var hit in hitsArray.EnumerateArray())
                {
                    if (!hit.TryGetProperty("_id", out var idProp))
                    {
                        continue;
                    }

                    var idStr = idProp.GetString();
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        continue;
                    }

                    float score = 0f;
                    if (hit.TryGetProperty("_score", out var scoreProp) && scoreProp.ValueKind == JsonValueKind.Number)
                    {
                        score = (float)scoreProp.GetDouble();
                    }

                    hits.Add(new OpenSearchHit(itemId, score));
                }
            }
        }

        return new OpenSearchSearchResponse(hits, totalHits, tookMs);
    }

    private static HttpRequestMessage CreateJsonRequest(
        HttpMethod method,
        string baseUrl,
        string relativePath,
        string jsonBody,
        ResolvedCredentials creds)
    {
        var req = CreateRequest(method, baseUrl, relativePath, creds);
        req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        return req;
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string baseUrl,
        string relativePath,
        ResolvedCredentials creds)
    {
        var req = new HttpRequestMessage(method, $"{baseUrl}{relativePath}");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        ApplyAuthHeader(req, creds);
        return req;
    }

    private static void ApplyAuthHeader(HttpRequestMessage request, ResolvedCredentials creds)
    {
        switch (creds.Mode)
        {
            case OpenSearchAuthMode.Basic when !string.IsNullOrEmpty(creds.Username) || !string.IsNullOrEmpty(creds.Password):
                var raw = $"{creds.Username ?? string.Empty}:{creds.Password ?? string.Empty}";
                var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", encoded);
                break;

            case OpenSearchAuthMode.ApiKey when !string.IsNullOrWhiteSpace(creds.Token):
                request.Headers.Authorization = new AuthenticationHeaderValue("ApiKey", creds.Token.Trim());
                break;

            case OpenSearchAuthMode.Bearer when !string.IsNullOrWhiteSpace(creds.Token):
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", creds.Token.Trim());
                break;
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        throw new HttpRequestException(
            $"OpenSearch request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {Truncate(body, 300)}",
            null,
            response.StatusCode);
    }

    private static HttpClient CreateHttpClient(bool ignoreCertErrors)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };

        if (ignoreCertErrors)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMinutes(2)
        };
    }

    private HttpClient GetClient(bool ignoreCertErrors) =>
        ignoreCertErrors ? _insecureClient : _standardClient;

    private static CancellationTokenSource CreateLinkedTimeout(CancellationToken ct, TimeSpan timeout)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        return cts;
    }

    public static string NormalizeBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException("OpenSearch URL is not configured.");
        }

        var trimmed = url.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"Invalid OpenSearch URL: '{url}'. Must start with http:// or https://.");
        }

        return trimmed;
    }

    public static string SanitizeIndexName(string? indexName)
    {
        var trimmed = (indexName ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return "jellyfin-items";
        }

        return trimmed;
    }

    private static string Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLen)
        {
            return value ?? string.Empty;
        }

        return value[..maxLen] + "...";
    }
}
