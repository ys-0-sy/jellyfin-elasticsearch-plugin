using System.Text.Json.Nodes;
using Jellyfin.Plugin.OpenSearch.Configuration;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Builds OpenSearch index settings and mappings tailored for fast multilingual (including Japanese) media search.
/// </summary>
public static class OpenSearchIndexDefinition
{
    /// <summary>
    /// Sub-field name holding the katakana reading of a text field (only created when Kuromoji is available).
    /// </summary>
    public const string ReadingSubField = "reading";

    private const string ReadingAnalyzer = "media_reading";
    private const string ReadingSearchAnalyzer = "media_reading_search";
    private const string ReadingCharFilter = "hiragana_to_katakana";
    private const int ReadingMaxShingle = 8;

    public static JsonObject BuildIndexPayload(PluginConfiguration config, bool useKuromoji)
    {
        var textAnalyzer = useKuromoji
            ? new JsonObject
            {
                ["type"] = "custom",
                ["tokenizer"] = "kuromoji_search",
                ["filter"] = new JsonArray(
                    "kuromoji_baseform",
                    "kuromoji_part_of_speech",
                    "cjk_width",
                    "ja_stop",
                    "kuromoji_stemmer",
                    "lowercase")
            }
            : new JsonObject
            {
                ["type"] = "custom",
                ["tokenizer"] = "standard",
                ["filter"] = new JsonArray("cjk_width", "lowercase", "cjk_bigram")
            };

        var tokenizers = new JsonObject
        {
            ["ngram_tokenizer"] = new JsonObject
            {
                ["type"] = "ngram",
                ["min_gram"] = 2,
                ["max_gram"] = 3,
                ["token_chars"] = new JsonArray("letter", "digit")
            }
        };

        if (useKuromoji)
        {
            tokenizers["kuromoji_search"] = new JsonObject
            {
                ["type"] = "kuromoji_tokenizer",
                ["mode"] = "search"
            };
            tokenizers["kuromoji_normal"] = new JsonObject
            {
                ["type"] = "kuromoji_tokenizer",
                ["mode"] = "normal"
            };
        }

        var filters = new JsonObject
        {
            ["edge_ngram_filter"] = new JsonObject
            {
                ["type"] = "edge_ngram",
                ["min_gram"] = 1,
                ["max_gram"] = 20
            }
        };

        var analyzers = new JsonObject
        {
            ["media_text"] = textAnalyzer,
            ["media_prefix"] = new JsonObject
            {
                ["type"] = "custom",
                ["tokenizer"] = "whitespace",
                ["filter"] = new JsonArray("cjk_width", "lowercase", "edge_ngram_filter")
            },
            ["media_prefix_search"] = new JsonObject
            {
                ["type"] = "custom",
                ["tokenizer"] = "whitespace",
                ["filter"] = new JsonArray("cjk_width", "lowercase")
            },
            ["media_ngram"] = new JsonObject
            {
                ["type"] = "custom",
                ["tokenizer"] = "ngram_tokenizer",
                ["filter"] = new JsonArray("cjk_width", "lowercase")
            }
        };

        var charFilters = new JsonObject();

        if (useKuromoji)
        {
            // Reading (yomi) search: "君の名は。" is indexed as katakana reading shingles
            // (キミ, キミノ, キミノナ, キミノナハ, ノナハ, ...) expanded to prefixes, so a kana query
            // such as "きみのなは" or "きみの" matches. The search side folds hiragana to katakana and
            // drops voiced marks via a char_filter; the index side does the same per token.
            charFilters[ReadingCharFilter] = new JsonObject
            {
                ["type"] = "mapping",
                ["mappings"] = BuildHiraganaToKatakanaMappings()
            };
            filters["reading_katakana"] = new JsonObject
            {
                ["type"] = "kuromoji_readingform",
                ["use_romaji"] = false
            };
            filters["reading_shingle"] = new JsonObject
            {
                ["type"] = "shingle",
                ["min_shingle_size"] = 2,
                ["max_shingle_size"] = ReadingMaxShingle,
                ["output_unigrams"] = true,
                ["token_separator"] = string.Empty
            };
            filters["reading_edge_ngram"] = new JsonObject
            {
                ["type"] = "edge_ngram",
                ["min_gram"] = 2,
                ["max_gram"] = 30
            };
            // Index side: no kana char_filter here - converting hiragana before tokenization would
            // corrupt Kuromoji's segmentation (e.g. "君ノ名ハ" -> メイ). Readings are already katakana;
            // voiced marks are folded per token so rendaku (神隠し = カミガクシ) still matches "かみかくし".
            var readingIndexFilters = new JsonArray("cjk_width", "lowercase", "reading_katakana");
            foreach (var (voiced, plain) in VoicedKatakanaPairs())
            {
                var name = $"reading_fold_{(int)voiced:x4}";
                filters[name] = new JsonObject
                {
                    ["type"] = "pattern_replace",
                    ["pattern"] = voiced.ToString(),
                    ["replacement"] = plain.ToString()
                };
                readingIndexFilters.Add(name);
            }

            readingIndexFilters.Add("reading_shingle");
            readingIndexFilters.Add("reading_edge_ngram");
            readingIndexFilters.Add("unique");
            analyzers[ReadingAnalyzer] = new JsonObject
            {
                ["type"] = "custom",
                ["tokenizer"] = "kuromoji_normal",
                ["filter"] = readingIndexFilters
            };
            analyzers[ReadingSearchAnalyzer] = new JsonObject
            {
                ["type"] = "custom",
                ["char_filter"] = new JsonArray(ReadingCharFilter),
                ["tokenizer"] = "keyword",
                ["filter"] = new JsonArray("cjk_width", "lowercase")
            };
        }

        var settings = new JsonObject
        {
            ["number_of_shards"] = Math.Max(1, config.NumberOfShards),
            ["number_of_replicas"] = Math.Max(0, config.NumberOfReplicas),
            ["max_ngram_diff"] = 20,
            ["max_shingle_diff"] = ReadingMaxShingle,
            ["analysis"] = new JsonObject
            {
                ["normalizer"] = new JsonObject
                {
                    ["lowercase_normalizer"] = new JsonObject
                    {
                        ["type"] = "custom",
                        ["filter"] = new JsonArray("lowercase")
                    }
                },
                ["char_filter"] = charFilters,
                ["filter"] = filters,
                ["tokenizer"] = tokenizers,
                ["analyzer"] = analyzers
            }
        };

        var mappings = new JsonObject
        {
            ["dynamic"] = false,
            ["properties"] = new JsonObject
            {
                ["id"] = KeywordField(),
                ["name"] = WithReading(RichTitleField(), useKuromoji),
                ["originalTitle"] = RichTitleField(),
                ["sortName"] = PrefixTextField(),
                ["seriesName"] = WithReading(PrefixTextField(), useKuromoji),
                ["seasonName"] = StandardTextField(),
                ["albumName"] = PrefixTextField(),
                ["artists"] = WithReading(ExactAndPrefixTextField(), useKuromoji),
                ["albumArtists"] = PrefixTextField(),
                ["people"] = WithReading(ExactAndPrefixTextField(), useKuromoji),
                ["overview"] = StandardTextField(),
                ["tagline"] = StandardTextField(),
                ["genres"] = TextWithKeywordField(),
                ["tags"] = TextWithKeywordField(),
                ["studios"] = TextWithKeywordField(),
                ["productionYear"] = new JsonObject { ["type"] = "integer" },
                ["itemType"] = KeywordField(),
                ["mediaType"] = KeywordField(),
                ["parentId"] = KeywordField(),
                ["ancestorIds"] = KeywordField(),
                ["communityRating"] = new JsonObject { ["type"] = "float" },
                ["dateCreated"] = new JsonObject { ["type"] = "date" },
                ["dateModified"] = new JsonObject { ["type"] = "date" },
                ["isVirtualItem"] = new JsonObject { ["type"] = "boolean" },
                ["isFolder"] = new JsonObject { ["type"] = "boolean" },
                ["providerIds"] = new JsonObject
                {
                    ["type"] = "keyword",
                    ["normalizer"] = "lowercase_normalizer"
                }
            }
        };

        return new JsonObject
        {
            ["settings"] = settings,
            ["mappings"] = mappings
        };
    }

    private static JsonObject WithReading(JsonObject field, bool useKuromoji)
    {
        if (useKuromoji && field["fields"] is JsonObject subFields)
        {
            subFields[ReadingSubField] = new JsonObject
            {
                ["type"] = "text",
                ["analyzer"] = ReadingAnalyzer,
                ["search_analyzer"] = ReadingSearchAnalyzer
            };
        }

        return field;
    }

    /// <summary>
    /// Search-side normalization for reading queries: hiragana to katakana, then voiced/semi-voiced
    /// katakana to their plain form (ガ->カ, パ->ハ, ヴ->ウ).
    /// </summary>
    private static JsonArray BuildHiraganaToKatakanaMappings()
    {
        var voiced = VoicedKatakanaPairs().ToDictionary(p => p.Voiced, p => p.Plain);
        var mappings = new JsonArray();
        for (var c = '\u3041'; c <= '\u3096'; c++)
        {
            var kata = (char)(c + 0x60);
            mappings.Add($"{c}=>{(voiced.TryGetValue(kata, out var plain) ? plain : kata)}");
        }

        foreach (var (v, p) in voiced)
        {
            mappings.Add($"{v}=>{p}");
        }

        return mappings;
    }

    private static IEnumerable<(char Voiced, char Plain)> VoicedKatakanaPairs()
    {
        // ガ行 ザ行 ダ行: voiced form is plain + 1 (カ U+30AB / ガ U+30AC ... ト U+30C8 / ド U+30C9).
        foreach (var plain in "カキクケコサシスセソタチツテト")
        {
            yield return ((char)(plain + 1), plain);
        }

        // バ行 (+1) and パ行 (+2) from ハ行.
        foreach (var plain in "ハヒフヘホ")
        {
            yield return ((char)(plain + 1), plain);
            yield return ((char)(plain + 2), plain);
        }

        yield return ('ヴ', 'ウ');
    }

    private static JsonObject KeywordField() => new() { ["type"] = "keyword" };

    private static JsonObject StandardTextField() => new()
    {
        ["type"] = "text",
        ["analyzer"] = "media_text"
    };

    private static JsonObject TextWithKeywordField() => new()
    {
        ["type"] = "text",
        ["analyzer"] = "media_text",
        ["fields"] = new JsonObject
        {
            ["keyword"] = new JsonObject
            {
                ["type"] = "keyword",
                ["normalizer"] = "lowercase_normalizer"
            }
        }
    };

    private static JsonObject PrefixTextField() => new()
    {
        ["type"] = "text",
        ["analyzer"] = "media_text",
        ["fields"] = new JsonObject
        {
            ["prefix"] = new JsonObject
            {
                ["type"] = "text",
                ["analyzer"] = "media_prefix",
                ["search_analyzer"] = "media_prefix_search"
            }
        }
    };

    private static JsonObject ExactAndPrefixTextField() => new()
    {
        ["type"] = "text",
        ["analyzer"] = "media_text",
        ["fields"] = new JsonObject
        {
            ["exact"] = new JsonObject
            {
                ["type"] = "keyword",
                ["normalizer"] = "lowercase_normalizer"
            },
            ["prefix"] = new JsonObject
            {
                ["type"] = "text",
                ["analyzer"] = "media_prefix",
                ["search_analyzer"] = "media_prefix_search"
            }
        }
    };

    private static JsonObject RichTitleField() => new()
    {
        ["type"] = "text",
        ["analyzer"] = "media_text",
        ["fields"] = new JsonObject
        {
            ["exact"] = new JsonObject
            {
                ["type"] = "keyword",
                ["normalizer"] = "lowercase_normalizer"
            },
            ["prefix"] = new JsonObject
            {
                ["type"] = "text",
                ["analyzer"] = "media_prefix",
                ["search_analyzer"] = "media_prefix_search"
            },
            ["ngram"] = new JsonObject
            {
                ["type"] = "text",
                ["analyzer"] = "media_ngram",
                ["search_analyzer"] = "media_ngram"
            }
        }
    };
}
