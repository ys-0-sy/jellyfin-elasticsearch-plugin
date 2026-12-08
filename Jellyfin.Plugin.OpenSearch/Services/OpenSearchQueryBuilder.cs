using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.OpenSearch.Configuration;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Translates Jellyfin <see cref="SearchProviderQuery"/> instances into high-relevance OpenSearch DSL JSON payloads.
/// </summary>
public static partial class OpenSearchQueryBuilder
{
    [GeneratedRegex(@"\b(19\d{2}|20\d{2}|2100)\b", RegexOptions.Compiled)]
    private static partial Regex YearRegex();

    // Hiragana, katakana (incl. prolonged sound mark / middle dot), half-width katakana and whitespace.
    [GeneratedRegex(@"^[\u3041-\u309F\u30A0-\u30FF\uFF66-\uFF9F\s\u3000]+$", RegexOptions.Compiled)]
    private static partial Regex KanaOnlyRegex();

    [GeneratedRegex(@"[\s\u3000]+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceRegex();

    /// <summary>
    /// Returns true when the term consists only of kana, i.e. it is a candidate for reading (yomi) search.
    /// </summary>
    public static bool IsKanaReadingQuery(string? term)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return false;
        }

        var compact = WhitespaceRegex().Replace(term, string.Empty);
        return compact.Length >= 2 && KanaOnlyRegex().IsMatch(term);
    }

    public static JsonObject BuildSearchPayload(SearchProviderQuery query, PluginConfiguration config)
    {
        var rawTerm = (query.SearchTerm ?? string.Empty).Trim();
        var limit = query.Limit.GetValueOrDefault(config.DefaultMaxResults);
        if (limit <= 0)
        {
            limit = Math.Max(1, config.DefaultMaxResults);
        }

        var filters = new JsonArray();
        var mustNot = new JsonArray();

        if (!config.IndexVirtualItems)
        {
            filters.Add(new JsonObject
            {
                ["term"] = new JsonObject { ["isVirtualItem"] = false }
            });
        }

        // Per Jellyfin 12.4 SearchProviderQuery contract:
        // When IncludeItemTypes is non-empty, it is authoritative and ExcludeItemTypes does not apply.
        if (query.IncludeItemTypes is { Length: > 0 })
        {
            var values = new JsonArray();
            foreach (var kind in query.IncludeItemTypes)
            {
                values.Add(kind.ToString());
            }

            filters.Add(new JsonObject
            {
                ["terms"] = new JsonObject { ["itemType"] = values }
            });
        }
        else if (query.ExcludeItemTypes is { Length: > 0 })
        {
            var values = new JsonArray();
            foreach (var kind in query.ExcludeItemTypes)
            {
                values.Add(kind.ToString());
            }

            mustNot.Add(new JsonObject
            {
                ["terms"] = new JsonObject { ["itemType"] = values }
            });
        }

        // MediaTypes is an additional AND constraint alongside item types.
        if (query.MediaTypes is { Length: > 0 })
        {
            var values = new JsonArray();
            foreach (var mediaType in query.MediaTypes)
            {
                values.Add(mediaType.ToString());
            }

            filters.Add(new JsonObject
            {
                ["terms"] = new JsonObject { ["mediaType"] = values }
            });
        }

        // ParentId scopes to the entire subtree, matched via pre-indexed ancestorIds.
        if (query.ParentId.HasValue && query.ParentId.Value != Guid.Empty)
        {
            filters.Add(new JsonObject
            {
                ["term"] = new JsonObject { ["ancestorIds"] = query.ParentId.Value.ToString("D") }
            });
        }

        var should = new JsonArray();
        var lowered = rawTerm.ToLowerInvariant();

        // 1. Exact normalized match boosts
        should.Add(new JsonObject
        {
            ["term"] = new JsonObject
            {
                ["name.exact"] = new JsonObject { ["value"] = lowered, ["boost"] = 25.0 }
            }
        });
        should.Add(new JsonObject
        {
            ["term"] = new JsonObject
            {
                ["originalTitle.exact"] = new JsonObject { ["value"] = lowered, ["boost"] = 20.0 }
            }
        });
        should.Add(new JsonObject
        {
            ["term"] = new JsonObject
            {
                ["artists.exact"] = new JsonObject { ["value"] = lowered, ["boost"] = 12.0 }
            }
        });
        if (config.IndexPeople)
        {
            should.Add(new JsonObject
            {
                ["term"] = new JsonObject
                {
                    ["people.exact"] = new JsonObject { ["value"] = lowered, ["boost"] = 12.0 }
                }
            });
        }

        // External provider ID exact match (e.g. tt0133093, tmdb:603)
        should.Add(new JsonObject
        {
            ["term"] = new JsonObject
            {
                ["providerIds"] = new JsonObject { ["value"] = lowered, ["boost"] = 18.0 }
            }
        });

        // 2. Prefix / typeahead matches
        var prefixFields = new JsonArray
        {
            "name.prefix^10",
            "originalTitle.prefix^8",
            "sortName.prefix^4",
            "seriesName.prefix^5",
            "albumName.prefix^5",
            "artists.prefix^6",
            "albumArtists.prefix^4"
        };
        if (config.IndexPeople)
        {
            prefixFields.Add("people.prefix^5");
        }

        should.Add(new JsonObject
        {
            ["multi_match"] = new JsonObject
            {
                ["query"] = rawTerm,
                ["type"] = "best_fields",
                ["fields"] = prefixFields,
                ["operator"] = "and"
            }
        });

        // 3. Phrase matches on primary title fields
        should.Add(new JsonObject
        {
            ["match_phrase"] = new JsonObject
            {
                ["name"] = new JsonObject { ["query"] = rawTerm, ["slop"] = 1, ["boost"] = 14.0 }
            }
        });
        should.Add(new JsonObject
        {
            ["match_phrase"] = new JsonObject
            {
                ["originalTitle"] = new JsonObject { ["query"] = rawTerm, ["slop"] = 1, ["boost"] = 11.0 }
            }
        });

        // 4. Full-text multi-field match with optional typo tolerance (fuzziness)
        var textFields = new JsonArray
        {
            "name^6",
            "originalTitle^5",
            "seriesName^3.5",
            "seasonName^1.5",
            "albumName^3.5",
            "artists^4",
            "albumArtists^2.5",
            "genres^1.5",
            "tags^2",
            "studios^1.5",
            "tagline^1.5"
        };
        if (config.IndexPeople)
        {
            textFields.Add("people^3.5");
        }

        if (config.SearchInOverview)
        {
            textFields.Add("overview^1");
        }

        var fullTextMatch = new JsonObject
        {
            ["query"] = rawTerm,
            ["type"] = "best_fields",
            ["fields"] = textFields,
            ["tie_breaker"] = 0.3
        };

        var enableFuzzy = config.EnableFuzzySearch && rawTerm.Length >= Math.Max(2, config.FuzzyMinTermLength);
        if (enableFuzzy)
        {
            fullTextMatch["fuzziness"] = "AUTO";
            fullTextMatch["prefix_length"] = 1;
            fullTextMatch["max_expansions"] = 32;
        }

        should.Add(new JsonObject
        {
            ["multi_match"] = fullTextMatch
        });

        // 5. Substring / CJK N-gram match for terms of 2+ characters
        if (rawTerm.Length >= 2)
        {
            should.Add(new JsonObject
            {
                ["multi_match"] = new JsonObject
                {
                    ["query"] = rawTerm,
                    ["type"] = "best_fields",
                    ["fields"] = new JsonArray("name.ngram^3", "originalTitle.ngram^2.5"),
                    ["minimum_should_match"] = "75%"
                }
            });
        }

        // 5b. Compound (cross-field) search, e.g. "<performer> <title words>" or "<series> <year>".
        //  - cross_fields treats the main text fields as one big field, so every analyzed token must
        //    appear in *some* field. Also covers unspaced input that Kuromoji splits into words.
        //  - For whitespace-separated terms, every term must match at least one field (any strategy:
        //    full-text/fuzzy, prefix, n-gram, exact person/artist, reading, year).
        var crossFields = new JsonArray
        {
            "name^6",
            "originalTitle^5",
            "seriesName^3.5",
            "albumName^3",
            "artists^4",
            "albumArtists^2.5",
            "genres^1.5",
            "tags^2",
            "studios^1.5"
        };
        if (config.IndexPeople)
        {
            crossFields.Add("people^4");
        }

        should.Add(new JsonObject
        {
            ["multi_match"] = new JsonObject
            {
                ["query"] = rawTerm,
                ["type"] = "cross_fields",
                ["fields"] = crossFields,
                ["operator"] = "and",
                ["boost"] = 4.0
            }
        });

        var terms = SplitTerms(rawTerm);
        if (terms.Count >= 2)
        {
            var perTerm = new JsonArray();
            foreach (var term in terms)
            {
                perTerm.Add(BuildSingleTermClause(term, config));
            }

            should.Add(new JsonObject
            {
                ["bool"] = new JsonObject
                {
                    ["must"] = perTerm,
                    ["boost"] = 8.0
                }
            });
        }

        // 6. Japanese reading (yomi) match: "きみのなは" -> 君の名は。 (requires Kuromoji-based index;
        // the ".reading" sub-fields simply do not exist otherwise, so the clause is a harmless no-op).
        if (IsKanaReadingQuery(rawTerm))
        {
            var readingFields = new JsonArray
            {
                $"name.{OpenSearchIndexDefinition.ReadingSubField}^9",
                $"seriesName.{OpenSearchIndexDefinition.ReadingSubField}^4",
                $"artists.{OpenSearchIndexDefinition.ReadingSubField}^4"
            };
            if (config.IndexPeople)
            {
                readingFields.Add($"people.{OpenSearchIndexDefinition.ReadingSubField}^3");
            }

            should.Add(new JsonObject
            {
                ["multi_match"] = new JsonObject
                {
                    ["query"] = WhitespaceRegex().Replace(rawTerm, string.Empty),
                    ["type"] = "best_fields",
                    ["fields"] = readingFields
                }
            });
        }

        // 7. Optional production year match when query contains a 4-digit year
        var yearMatch = YearRegex().Match(rawTerm);
        if (yearMatch.Success && int.TryParse(yearMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            should.Add(new JsonObject
            {
                ["term"] = new JsonObject
                {
                    ["productionYear"] = new JsonObject { ["value"] = year, ["boost"] = 3.0 }
                }
            });
        }

        var boolQuery = new JsonObject
        {
            ["should"] = should,
            ["minimum_should_match"] = 1
        };

        if (filters.Count > 0)
        {
            boolQuery["filter"] = filters;
        }

        if (mustNot.Count > 0)
        {
            boolQuery["must_not"] = mustNot;
        }

        var timeoutMs = Math.Clamp(config.SearchTimeoutMs, 200, 30000);

        return new JsonObject
        {
            ["size"] = limit,
            ["_source"] = false,
            ["timeout"] = $"{timeoutMs}ms",
            ["query"] = new JsonObject
            {
                ["bool"] = boolQuery
            }
        };
    }

    /// <summary>
    /// Splits a query into whitespace-separated terms (half- and full-width spaces), capped to keep queries bounded.
    /// </summary>
    public static IReadOnlyList<string> SplitTerms(string? rawTerm)
    {
        if (string.IsNullOrWhiteSpace(rawTerm))
        {
            return [];
        }

        return WhitespaceRegex()
            .Split(rawTerm.Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxCompoundTerms)
            .ToArray();
    }

    private const int MaxCompoundTerms = 8;

    /// <summary>
    /// A clause that is satisfied when a single term matches any searchable field by any strategy.
    /// </summary>
    private static JsonObject BuildSingleTermClause(string term, PluginConfiguration config)
    {
        var lowered = term.ToLowerInvariant();
        var queries = new JsonArray();

        var textFields = new JsonArray
        {
            "name^6",
            "originalTitle^5",
            "seriesName^3.5",
            "albumName^3",
            "artists^4",
            "albumArtists^2.5",
            "genres^1.5",
            "tags^2",
            "studios^1.5"
        };
        var prefixFields = new JsonArray
        {
            "name.prefix^5",
            "originalTitle.prefix^4",
            "seriesName.prefix^3",
            "albumName.prefix^3",
            "artists.prefix^4",
            "albumArtists.prefix^2"
        };
        if (config.IndexPeople)
        {
            textFields.Add("people^4");
            prefixFields.Add("people.prefix^4");
        }

        var textMatch = new JsonObject
        {
            ["query"] = term,
            ["type"] = "best_fields",
            ["fields"] = textFields,
            ["operator"] = "and"
        };
        if (config.EnableFuzzySearch && term.Length >= Math.Max(2, config.FuzzyMinTermLength))
        {
            textMatch["fuzziness"] = "AUTO";
            textMatch["prefix_length"] = 1;
            textMatch["max_expansions"] = 32;
        }

        queries.Add(new JsonObject { ["multi_match"] = textMatch });
        queries.Add(new JsonObject
        {
            ["multi_match"] = new JsonObject
            {
                ["query"] = term,
                ["type"] = "best_fields",
                ["fields"] = prefixFields
            }
        });

        if (term.Length >= 2)
        {
            queries.Add(new JsonObject
            {
                ["multi_match"] = new JsonObject
                {
                    ["query"] = term,
                    ["type"] = "best_fields",
                    ["fields"] = new JsonArray("name.ngram^2", "originalTitle.ngram^1.5"),
                    ["minimum_should_match"] = "75%"
                }
            });
        }

        queries.Add(new JsonObject
        {
            ["term"] = new JsonObject { ["artists.exact"] = new JsonObject { ["value"] = lowered, ["boost"] = 6.0 } }
        });
        if (config.IndexPeople)
        {
            queries.Add(new JsonObject
            {
                ["term"] = new JsonObject { ["people.exact"] = new JsonObject { ["value"] = lowered, ["boost"] = 6.0 } }
            });
        }

        if (IsKanaReadingQuery(term))
        {
            var readingFields = new JsonArray
            {
                $"name.{OpenSearchIndexDefinition.ReadingSubField}^4",
                $"seriesName.{OpenSearchIndexDefinition.ReadingSubField}^3",
                $"artists.{OpenSearchIndexDefinition.ReadingSubField}^3"
            };
            if (config.IndexPeople)
            {
                readingFields.Add($"people.{OpenSearchIndexDefinition.ReadingSubField}^3");
            }

            queries.Add(new JsonObject
            {
                ["multi_match"] = new JsonObject
                {
                    ["query"] = term,
                    ["type"] = "best_fields",
                    ["fields"] = readingFields
                }
            });
        }

        var yearMatch = YearRegex().Match(term);
        if (yearMatch.Success && yearMatch.Value.Length == term.Length
            && int.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            queries.Add(new JsonObject
            {
                ["term"] = new JsonObject { ["productionYear"] = new JsonObject { ["value"] = year, ["boost"] = 3.0 } }
            });
        }

        return new JsonObject
        {
            ["dis_max"] = new JsonObject
            {
                ["queries"] = queries,
                ["tie_breaker"] = 0.2
            }
        };
    }
}
