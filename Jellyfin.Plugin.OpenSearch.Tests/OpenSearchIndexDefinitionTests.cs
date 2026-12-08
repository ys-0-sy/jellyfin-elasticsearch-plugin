using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Services;
using Xunit;

namespace Jellyfin.Plugin.OpenSearch.Tests;

public class OpenSearchIndexDefinitionTests
{
    [Fact]
    public void BuildIndexPayload_WithKuromoji_ConfiguresJapaneseMorphologicalAnalyzer()
    {
        var config = new PluginConfiguration { NumberOfShards = 2, NumberOfReplicas = 1 };

        var payload = OpenSearchIndexDefinition.BuildIndexPayload(config, useKuromoji: true);

        Assert.Equal(2, payload["settings"]!["number_of_shards"]!.GetValue<int>());
        Assert.Equal(1, payload["settings"]!["number_of_replicas"]!.GetValue<int>());
        Assert.Equal("kuromoji_search", payload["settings"]!["analysis"]!["analyzer"]!["media_text"]!["tokenizer"]!.GetValue<string>());
        Assert.NotNull(payload["settings"]!["analysis"]!["tokenizer"]!["kuromoji_search"]);

        var props = payload["mappings"]!["properties"]!;
        Assert.NotNull(props["name"]!["fields"]!["exact"]);
        Assert.NotNull(props["name"]!["fields"]!["prefix"]);
        Assert.NotNull(props["name"]!["fields"]!["ngram"]);
        Assert.Equal("keyword", props["ancestorIds"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void BuildIndexPayload_WithoutKuromoji_UsesStandardCjkBigramAnalyzer()
    {
        var config = new PluginConfiguration();

        var payload = OpenSearchIndexDefinition.BuildIndexPayload(config, useKuromoji: false);

        var mediaText = payload["settings"]!["analysis"]!["analyzer"]!["media_text"]!;
        Assert.Equal("standard", mediaText["tokenizer"]!.GetValue<string>());
        var filters = mediaText["filter"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Contains("cjk_width", filters);
        Assert.Contains("cjk_bigram", filters);
        Assert.Null(payload["settings"]!["analysis"]!["tokenizer"]!["kuromoji_search"]);
    }

    [Fact]
    public void BuildIndexPayload_ReadingSubFieldOnlyWithKuromoji()
    {
        var config = new PluginConfiguration();

        var withKuromoji = OpenSearchIndexDefinition.BuildIndexPayload(config, useKuromoji: true);
        var reading = withKuromoji["mappings"]!["properties"]!["name"]!["fields"]!["reading"]!;
        Assert.Equal("media_reading", reading["analyzer"]!.GetValue<string>());
        Assert.Equal("media_reading_search", reading["search_analyzer"]!.GetValue<string>());
        var analysis = withKuromoji["settings"]!["analysis"]!;
        Assert.Equal("kuromoji_readingform", analysis["filter"]!["reading_katakana"]!["type"]!.GetValue<string>());
        var mappings = analysis["char_filter"]!["hiragana_to_katakana"]!["mappings"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Contains("き=>キ", mappings);
        Assert.Contains("ゔ=>ウ", mappings);
        Assert.Contains("が=>カ", mappings);
        Assert.Contains("ぱ=>ハ", mappings);
        Assert.Contains("ボ=>ホ", mappings);
        var readingAnalyzer = analysis["analyzer"]!["media_reading"]!;
        Assert.Null(readingAnalyzer["char_filter"]);
        var readingFilters = readingAnalyzer["filter"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.True(readingFilters.IndexOf("reading_katakana") < readingFilters.IndexOf("reading_shingle"));
        Assert.Equal("カ", analysis["filter"]!["reading_fold_30ac"]!["replacement"]!.GetValue<string>());

        var withoutKuromoji = OpenSearchIndexDefinition.BuildIndexPayload(config, useKuromoji: false);
        Assert.Null(withoutKuromoji["mappings"]!["properties"]!["name"]!["fields"]!["reading"]);
        Assert.Null(withoutKuromoji["settings"]!["analysis"]!["analyzer"]!["media_reading"]);
    }
}
