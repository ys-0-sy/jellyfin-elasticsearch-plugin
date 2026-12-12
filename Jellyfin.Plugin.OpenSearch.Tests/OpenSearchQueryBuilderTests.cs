using Jellyfin.Data.Enums;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Services;
using MediaBrowser.Controller.Library;
using Xunit;

namespace Jellyfin.Plugin.OpenSearch.Tests;

public class OpenSearchQueryBuilderTests
{
    [Fact]
    public void BuildSearchPayload_IncludeItemTypesTakesPrecedenceOverExcludeItemTypes()
    {
        var query = new SearchProviderQuery
        {
            SearchTerm = "千と千尋",
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            ExcludeItemTypes = [BaseItemKind.Episode],
            MediaTypes = [MediaType.Video],
            Limit = 25
        };
        var config = new PluginConfiguration();

        var payload = OpenSearchQueryBuilder.BuildSearchPayload(query, config);

        Assert.Equal(25, payload["size"]!.GetValue<int>());
        Assert.False(payload["_source"]!.GetValue<bool>());

        var boolNode = payload["query"]!["bool"]!;
        var filters = boolNode["filter"]!.AsArray();
        Assert.Contains(filters, f => f!["terms"]?["itemType"] is not null);
        Assert.Contains(filters, f => f!["terms"]?["mediaType"] is not null);
        Assert.Null(boolNode["must_not"]);
    }

    [Fact]
    public void BuildSearchPayload_StudioAndGenreHintQueryFiltersOnThoseItemTypes()
    {
        // Shape of the provider query that /Search/Hints builds for includeMedia=false with genres and studios on.
        var query = new SearchProviderQuery
        {
            SearchTerm = "ジブリ",
            IncludeItemTypes = [BaseItemKind.Genre, BaseItemKind.MusicGenre, BaseItemKind.Studio],
            ExcludeItemTypes = [BaseItemKind.Year, BaseItemKind.Folder, BaseItemKind.CollectionFolder]
        };
        var config = new PluginConfiguration();

        var payload = OpenSearchQueryBuilder.BuildSearchPayload(query, config);

        var filters = payload["query"]!["bool"]!["filter"]!.AsArray();
        var itemTypes = filters
            .Select(f => f!["terms"]?["itemType"])
            .Single(n => n is not null)!
            .AsArray()
            .Select(x => x!.GetValue<string>())
            .ToList();
        Assert.Equal(["Genre", "MusicGenre", "Studio"], itemTypes);
    }

    [Fact]
    public void BuildSearchPayload_ExcludeItemTypesAppliedWhenIncludeIsEmpty()
    {
        var query = new SearchProviderQuery
        {
            SearchTerm = "matrix",
            ExcludeItemTypes = [BaseItemKind.Episode, BaseItemKind.Season]
        };
        var config = new PluginConfiguration();

        var payload = OpenSearchQueryBuilder.BuildSearchPayload(query, config);

        var mustNot = payload["query"]!["bool"]!["must_not"]!.AsArray();
        var excluded = mustNot[0]!["terms"]!["itemType"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Contains("Episode", excluded);
        Assert.Contains("Season", excluded);
    }

    [Fact]
    public void BuildSearchPayload_ParentIdFiltersOnAncestorIds()
    {
        var libraryId = Guid.NewGuid();
        var query = new SearchProviderQuery
        {
            SearchTerm = "interstellar 2014",
            ParentId = libraryId
        };
        var config = new PluginConfiguration { EnableFuzzySearch = true, FuzzyMinTermLength = 3 };

        var payload = OpenSearchQueryBuilder.BuildSearchPayload(query, config);

        var filters = payload["query"]!["bool"]!["filter"]!.AsArray();
        var ancestorFilter = filters.FirstOrDefault(f => f!["term"]?["ancestorIds"] is not null);
        Assert.NotNull(ancestorFilter);
        Assert.Equal(libraryId.ToString("D"), ancestorFilter!["term"]!["ancestorIds"]!.GetValue<string>());

        var should = payload["query"]!["bool"]!["should"]!.AsArray();
        Assert.Contains(should, s => s!["term"]?["productionYear"]?["value"]?.GetValue<int>() == 2014);
    }

    [Fact]
    public void BuildSearchPayload_DisablesFuzzinessForShortQueries()
    {
        var query = new SearchProviderQuery { SearchTerm = "ai" };
        var config = new PluginConfiguration { EnableFuzzySearch = true, FuzzyMinTermLength = 3 };

        var payload = OpenSearchQueryBuilder.BuildSearchPayload(query, config);
        var json = payload.ToJsonString();

        Assert.DoesNotContain("\"fuzziness\"", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("きみのなは", true)]
    [InlineData("キミ ノ ナハ", true)]
    [InlineData("ﾄﾄﾛ", true)]
    [InlineData("君の名は", false)]
    [InlineData("totoro", false)]
    [InlineData("き", false)]
    public void IsKanaReadingQuery_DetectsKanaOnlyTerms(string term, bool expected)
    {
        Assert.Equal(expected, OpenSearchQueryBuilder.IsKanaReadingQuery(term));
    }

    [Fact]
    public void BuildSearchPayload_AddsReadingClauseOnlyForKanaQueries()
    {
        var config = new PluginConfiguration();

        var kana = OpenSearchQueryBuilder.BuildSearchPayload(new SearchProviderQuery { SearchTerm = "きみの なは" }, config).ToJsonString();
        Assert.Contains("name.reading^9", kana);
        Assert.Contains("\"query\":\"きみのなは\"", System.Text.RegularExpressions.Regex.Unescape(kana));

        var kanji = OpenSearchQueryBuilder.BuildSearchPayload(new SearchProviderQuery { SearchTerm = "君の名は" }, config).ToJsonString();
        Assert.DoesNotContain("name.reading", kanji);
    }

    [Fact]
    public void SplitTerms_HandlesHalfAndFullWidthSpaces()
    {
        Assert.Equal(["新海誠", "天気の子", "2019"], OpenSearchQueryBuilder.SplitTerms(" 新海誠\u3000天気の子  2019 "));
        Assert.Single(OpenSearchQueryBuilder.SplitTerms("君の名は"));
        Assert.Empty(OpenSearchQueryBuilder.SplitTerms("   "));
    }

    [Fact]
    public void BuildSearchPayload_MultiTermQueryRequiresEveryTermAcrossFields()
    {
        var config = new PluginConfiguration { IndexPeople = true };

        var payload = OpenSearchQueryBuilder.BuildSearchPayload(new SearchProviderQuery { SearchTerm = "新海誠 てんき 2019" }, config);
        var should = payload["query"]!["bool"]!["should"]!.AsArray();

        var cross = should.Single(n => n!["multi_match"]?["type"]?.GetValue<string>() == "cross_fields")!["multi_match"]!;
        Assert.Equal("and", cross["operator"]!.GetValue<string>());
        Assert.Contains(cross["fields"]!.AsArray(), f => f!.GetValue<string>() == "people^4");

        var compound = should.Single(n => n!["bool"]?["must"] is not null)!["bool"]!["must"]!.AsArray();
        Assert.Equal(3, compound.Count);
        var json = compound.ToJsonString();
        Assert.Contains("people.exact", json);
        Assert.Contains("name.reading^4", json);   // "てんき" is kana -> reading clause
        Assert.Contains("productionYear", json);   // "2019" -> year clause
    }

    [Fact]
    public void BuildSearchPayload_SingleTermQueryHasNoPerTermCompoundClause()
    {
        var payload = OpenSearchQueryBuilder.BuildSearchPayload(new SearchProviderQuery { SearchTerm = "interstellar" }, new PluginConfiguration());
        var should = payload["query"]!["bool"]!["should"]!.AsArray();
        Assert.DoesNotContain(should, n => n!["bool"]?["must"] is not null);
        Assert.Contains(should, n => n!["multi_match"]?["type"]?.GetValue<string>() == "cross_fields");
    }
}
