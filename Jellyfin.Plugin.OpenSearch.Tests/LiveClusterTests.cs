using Jellyfin.Data.Enums;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Models;
using Jellyfin.Plugin.OpenSearch.Services;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.OpenSearch.Tests;

/// <summary>
/// End-to-end checks against a real OpenSearch/Elasticsearch cluster.
/// Runs only when JF_SEARCH_LIVE_URL is set; credentials come from
/// JELLYFIN_OPENSEARCH_USERNAME / JELLYFIN_OPENSEARCH_PASSWORD (never stored).
/// Creates a throwaway index and deletes it afterwards.
/// </summary>
public class LiveClusterTests
{
    private readonly ITestOutputHelper _output;

    public LiveClusterTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task FullRoundTrip_AgainstLiveCluster()
    {
        var url = Environment.GetEnvironmentVariable("JF_SEARCH_LIVE_URL");
        if (string.IsNullOrWhiteSpace(url))
        {
            _output.WriteLine("JF_SEARCH_LIVE_URL not set; skipping live cluster test.");
            return;
        }

        var alias = "jf-livetest-" + Guid.NewGuid().ToString("N")[..8];
        var physical = alias + "-v1";
        var config = new PluginConfiguration
        {
            OpenSearchUrl = url,
            IndexName = alias,
            AuthMode = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("JELLYFIN_OPENSEARCH_PASSWORD"))
                ? OpenSearchAuthMode.None
                : OpenSearchAuthMode.Basic
        };

        using var client = new OpenSearchHttpClient(new CredentialProvider(), NullLogger<OpenSearchHttpClient>.Instance);
        var ct = CancellationToken.None;

        var info = await client.GetClusterInfoAsync(config, ct);
        _output.WriteLine($"Connected={info.Connected} Cluster={info.ClusterName} Version={info.Version} Distribution={info.Distribution ?? "(none)"} Kuromoji={info.HasKuromojiPlugin} Error={info.ErrorMessage}");
        Assert.True(info.Connected, info.ErrorMessage);

        var movieKind = BaseItemKind.Movie.ToString();
        var docs = new (Guid Id, string Name, string? Original, int Year, string Kind, string[] People)[]
        {
            (Guid.NewGuid(), "千と千尋の神隠し", "Spirited Away", 2001, movieKind, ["宮崎駿", "柊瑠美"]),
            (Guid.NewGuid(), "君の名は。", "Your Name.", 2016, movieKind, ["新海誠", "神木隆之介"]),
            (Guid.NewGuid(), "天気の子", "Weathering with You", 2019, movieKind, ["新海誠", "醍醐虎汰朗"]),
            (Guid.NewGuid(), "となりのトトロ", "My Neighbor Totoro", 1988, movieKind, ["宮崎駿", "日高のり子"]),
            (Guid.NewGuid(), "The Matrix", null, 1999, movieKind, ["Keanu Reeves", "Laurence Fishburne"]),
            (Guid.NewGuid(), "John Wick", null, 2014, movieKind, ["Keanu Reeves"]),
            (Guid.NewGuid(), "Interstellar", null, 2014, movieKind, ["Matthew McConaughey"]),
            (Guid.NewGuid(), "進撃の巨人", "Attack on Titan", 2013, BaseItemKind.Series.ToString(), []),
        };

        try
        {
            await client.CreateIndexAsync(config, physical, info.HasKuromojiPlugin, ct);
            await client.SwapAliasAsync(config, alias, physical, [], ct);

            var bulk = await client.BulkIndexAndDeleteAsync(
                config,
                alias,
                docs.Select(d => new OpenSearchMediaDocument
                {
                    Id = d.Id.ToString("D"),
                    Name = d.Name,
                    OriginalTitle = d.Original,
                    SortName = d.Name,
                    ProductionYear = d.Year,
                    People = d.People,
                    ItemType = d.Kind,
                    MediaType = "Video"
                }).ToList(),
                [],
                ct);
            _output.WriteLine($"Bulk indexed={bulk.IndexedCount} failed={bulk.FailedCount} firstError={bulk.FirstError}");
            Assert.Equal(docs.Length, bulk.IndexedCount);

            await client.RefreshIndexAsync(config, alias, ct);

            var cases = new (string Term, string Expected, BaseItemKind[]? Include)[]
            {
                ("千尋", "千と千尋の神隠し", null),
                ("神隠し", "千と千尋の神隠し", null),
                ("君の名", "君の名は。", null),
                ("きみのなは", "君の名は。", null),
                ("キミノナ", "君の名は。", null),
                ("ちひろ", "千と千尋の神隠し", null),
                ("かみかくし", "千と千尋の神隠し", null),
                ("てんきのこ", "天気の子", null),
                ("しんげきのきょじん", "進撃の巨人", null),
                ("となりの", "となりのトトロ", null),
                ("トトロ", "となりのトトロ", null),
                ("spirited", "千と千尋の神隠し", null),
                ("matrx", "The Matrix", null),
                ("inter", "Interstellar", null),
                ("interstellar 2014", "Interstellar", null),
                ("巨人", "進撃の巨人", [BaseItemKind.Series]),
                // Compound person + title / year searches
                ("新海誠 天気", "天気の子", null),
                ("新海誠\u3000君の名", "君の名は。", null),
                ("宮崎駿 トトロ", "となりのトトロ", null),
                ("宮崎駿 2001", "千と千尋の神隠し", null),
                ("keanu matrix", "The Matrix", null),
                ("keanu wick", "John Wick", null),
                ("keanu 2014", "John Wick", null),
                ("しんかい てんきのこ", "天気の子", null),
                ("新海誠天気の子", "天気の子", null),
            };

            var byId = docs.ToDictionary(d => d.Id, d => d.Name);
            var failures = new List<string>();
            foreach (var (term, expected, include) in cases)
            {
                var res = await client.SearchAsync(
                    config,
                    new SearchProviderQuery { SearchTerm = term, Limit = 5, IncludeItemTypes = include ?? [] },
                    ct);
                var names = res.Hits.Select(h => byId.GetValueOrDefault(h.ItemId, h.ItemId.ToString())).ToList();
                var top = names.FirstOrDefault();
                var ok = top == expected;
                _output.WriteLine($"{(ok ? "OK  " : "MISS")} \"{term}\" took={res.TookMs}ms total={res.TotalHits} -> [{string.Join(", ", names)}]");
                if (!ok)
                {
                    failures.Add(term);
                }
            }

            if (failures.Count > 0 && info.HasKuromojiPlugin)
            {
                await DumpReadingTokensAsync(url, physical, docs.Select(d => d.Name).Concat(failures));
            }

            Assert.True(failures.Count == 0, "Top hit mismatch for: " + string.Join(", ", failures));
        }
        finally
        {
            await client.DeleteIndexAsync(config, physical, ct);
            _output.WriteLine($"Deleted test index {physical}");
        }
    }

    private async Task DumpReadingTokensAsync(string url, string index, IEnumerable<string> texts)
    {
        using var http = new HttpClient();
        var user = Environment.GetEnvironmentVariable("JELLYFIN_OPENSEARCH_USERNAME");
        var pass = Environment.GetEnvironmentVariable("JELLYFIN_OPENSEARCH_PASSWORD");
        if (!string.IsNullOrEmpty(pass))
        {
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{user}:{pass}")));
        }

        foreach (var text in texts)
        {
            var body = new System.Text.Json.Nodes.JsonObject { ["field"] = "name.reading", ["text"] = text }.ToJsonString();
            var resp = await http.PostAsync($"{url.TrimEnd('/')}/{index}/_analyze", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var tokens = doc.RootElement.TryGetProperty("tokens", out var t)
                ? string.Join(" ", t.EnumerateArray().Select(x => x.GetProperty("token").GetString()))
                : json;
            _output.WriteLine($"  [index-analyze] {text} => {tokens}");
            var sbody = new System.Text.Json.Nodes.JsonObject { ["analyzer"] = "media_reading_search", ["text"] = text }.ToJsonString();
            var sresp = await http.PostAsync($"{url.TrimEnd('/')}/{index}/_analyze", new StringContent(sbody, System.Text.Encoding.UTF8, "application/json"));
            using var sdoc = System.Text.Json.JsonDocument.Parse(await sresp.Content.ReadAsStringAsync());
            if (sdoc.RootElement.TryGetProperty("tokens", out var st))
            {
                _output.WriteLine($"  [search-analyze] {text} => {string.Join(" ", st.EnumerateArray().Select(x => x.GetProperty("token").GetString()))}");
            }
        }
    }
}

/// <summary>
/// Read-only check of compound (person + title) searches against an existing production index.
/// Runs only when JF_SEARCH_LIVE_URL and JF_SEARCH_LIVE_INDEX are set. Prints ranks/timings only.
/// </summary>
public class LiveExistingIndexTests
{
    private readonly ITestOutputHelper _output;

    public LiveExistingIndexTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task CompoundPersonTitleSearch_OnExistingIndex()
    {
        var url = Environment.GetEnvironmentVariable("JF_SEARCH_LIVE_URL");
        var index = Environment.GetEnvironmentVariable("JF_SEARCH_LIVE_INDEX");
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(index))
        {
            _output.WriteLine("JF_SEARCH_LIVE_URL / JF_SEARCH_LIVE_INDEX not set; skipping.");
            return;
        }

        var config = new PluginConfiguration { OpenSearchUrl = url, IndexName = index, AuthMode = OpenSearchAuthMode.Basic };
        using var http = new HttpClient();
        var user = Environment.GetEnvironmentVariable("JELLYFIN_OPENSEARCH_USERNAME");
        var pass = Environment.GetEnvironmentVariable("JELLYFIN_OPENSEARCH_PASSWORD");
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{user}:{pass}")));

        // Sample random documents that have people and a name.
        var sampleBody = """{"size":30,"_source":["id","name","people"],"query":{"function_score":{"query":{"bool":{"filter":[{"exists":{"field":"people"}}]}},"random_score":{"seed":42,"field":"_seq_no"}}}}""";
        var resp = await http.PostAsync($"{url.TrimEnd('/')}/{index}/_search", new StringContent(sampleBody, System.Text.Encoding.UTF8, "application/json"));
        using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var samples = new List<(Guid Id, string Query, string Mode)>();
        foreach (var hit in doc.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray())
        {
            var src = hit.GetProperty("_source");
            var name = src.GetProperty("name").GetString() ?? string.Empty;
            var people = src.GetProperty("people").EnumerateArray().Select(p => p.GetString()).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            if (people.Count == 0)
            {
                continue;
            }

            // Pick a title fragment: the longest whitespace-separated chunk after the product code, trimmed to 6 chars.
            var chunks = name.Split([' ', '　'], StringSplitOptions.RemoveEmptyEntries);
            var fragment = chunks.Skip(chunks.Length > 1 ? 1 : 0).OrderByDescending(c => c.Length).First();
            fragment = new string(fragment.Where(char.IsLetterOrDigit).Take(6).ToArray());
            if (fragment.Length < 2)
            {
                continue;
            }

            var id = Guid.Parse(src.GetProperty("id").GetString()!);
            samples.Add((id, $"{people[0]} {fragment}", "person+title"));
            samples.Add((id, $"{fragment} {people[0]}", "title+person"));
        }

        using var client = new OpenSearchHttpClient(new CredentialProvider(), NullLogger<OpenSearchHttpClient>.Instance);
        var ranks = new List<int>();
        var tooks = new List<long>();
        foreach (var (id, q, mode) in samples)
        {
            var res = await client.SearchAsync(config, new SearchProviderQuery { SearchTerm = q, Limit = 10 }, CancellationToken.None);
            var rank = res.Hits.Select((h, i) => (h, i)).Where(x => x.h.ItemId == id).Select(x => x.i + 1).FirstOrDefault();
            ranks.Add(rank);
            tooks.Add(res.TookMs);
        }

        var top1 = ranks.Count(r => r == 1);
        var top3 = ranks.Count(r => r is >= 1 and <= 3);
        var top10 = ranks.Count(r => r >= 1);
        tooks.Sort();
        _output.WriteLine($"queries={ranks.Count} top1={top1} top3={top3} top10={top10} took p50={tooks[tooks.Count / 2]}ms p95={tooks[(int)(tooks.Count * 0.95)]}ms max={tooks[^1]}ms");
        Assert.True(top10 >= ranks.Count * 0.9, $"Only {top10}/{ranks.Count} compound queries found the target in top 10.");
    }
}
