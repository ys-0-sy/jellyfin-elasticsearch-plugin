using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.OpenSearch.Configuration;

/// <summary>
/// OpenSearch authentication mode.
/// </summary>
public enum OpenSearchAuthMode
{
    /// <summary>
    /// No authentication (e.g., local OpenSearch with security disabled).
    /// </summary>
    None = 0,

    /// <summary>
    /// HTTP Basic authentication (username and password).
    /// </summary>
    Basic = 1,

    /// <summary>
    /// API Key header authentication (Authorization: ApiKey ...).
    /// </summary>
    ApiKey = 2,

    /// <summary>
    /// Bearer token authentication (Authorization: Bearer ...).
    /// </summary>
    Bearer = 3
}

/// <summary>
/// Analyzer strategy used when creating the OpenSearch index.
/// </summary>
public enum OpenSearchAnalyzerMode
{
    /// <summary>
    /// Automatically detect installed OpenSearch plugins (prefers Kuromoji for Japanese if available, otherwise CJK + N-gram).
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Built-in OpenSearch analyzers only (cjk_width + lowercase + edge_ngram + ngram). Works without extra OpenSearch plugins.
    /// </summary>
    StandardWithNgram = 1,

    /// <summary>
    /// Explicit Japanese Kuromoji morphological analyzer + N-gram (requires analysis-kuromoji plugin on OpenSearch).
    /// </summary>
    Kuromoji = 2,

    /// <summary>
    /// Do not create or manage index mappings automatically; use an existing user-managed index.
    /// </summary>
    Custom = 3
}

/// <summary>
/// Plugin configuration persisted by Jellyfin.
/// Credentials are intentionally excluded from this configuration so secrets are never written to disk.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether the OpenSearch search provider is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the OpenSearch endpoint URL (e.g. http://localhost:9200 or https://opensearch.local:9200).
    /// </summary>
    public string OpenSearchUrl { get; set; } = "http://localhost:9200";

    /// <summary>
    /// Gets or sets the index (or alias) name in OpenSearch.
    /// </summary>
    public string IndexName { get; set; } = "jellyfin-items";

    /// <summary>
    /// Gets or sets the authentication mode. Actual secrets are supplied at runtime in memory or via environment variables, never saved to XML.
    /// </summary>
    public OpenSearchAuthMode AuthMode { get; set; } = OpenSearchAuthMode.None;

    /// <summary>
    /// Gets or sets the environment variable name for Basic Auth username.
    /// </summary>
    public string UsernameEnvVar { get; set; } = "JELLYFIN_OPENSEARCH_USERNAME";

    /// <summary>
    /// Gets or sets the environment variable name for Basic Auth password.
    /// </summary>
    public string PasswordEnvVar { get; set; } = "JELLYFIN_OPENSEARCH_PASSWORD";

    /// <summary>
    /// Gets or sets the environment variable name for API Key / Bearer token.
    /// </summary>
    public string TokenEnvVar { get; set; } = "JELLYFIN_OPENSEARCH_API_KEY";

    /// <summary>
    /// Gets or sets a value indicating whether to ignore TLS/SSL certificate validation errors (useful for local self-signed certificates).
    /// </summary>
    public bool IgnoreCertificateErrors { get; set; } = false;

    /// <summary>
    /// Gets or sets the provider priority in Jellyfin ISearchManager. Lower values execute before SqlSearchProvider.
    /// </summary>
    public int SearchPriority { get; set; } = 10;

    /// <summary>
    /// Gets or sets the OpenSearch analyzer strategy.
    /// </summary>
    public OpenSearchAnalyzerMode AnalyzerMode { get; set; } = OpenSearchAnalyzerMode.Auto;

    /// <summary>
    /// Gets or sets a value indicating whether fuzzy matching (typo tolerance) is enabled.
    /// </summary>
    public bool EnableFuzzySearch { get; set; } = true;

    /// <summary>
    /// Gets or sets the minimum query length before fuzzy matching activates.
    /// </summary>
    public int FuzzyMinTermLength { get; set; } = 3;

    /// <summary>
    /// Gets or sets a value indicating whether item overview/synopsis text is included in search matching.
    /// </summary>
    public bool SearchInOverview { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether people (cast, directors, etc.) are indexed and searched.
    /// </summary>
    public bool IndexPeople { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether virtual/missing items should be indexed.
    /// </summary>
    public bool IndexVirtualItems { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether real-time library change events trigger incremental OpenSearch sync.
    /// </summary>
    public bool EnableRealtimeSync { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to use zero-downtime alias swapping during full reindex.
    /// </summary>
    public bool UseZeroDowntimeReindex { get; set; } = true;

    /// <summary>
    /// Gets or sets the HTTP search request timeout in milliseconds.
    /// </summary>
    public int SearchTimeoutMs { get; set; } = 2500;

    /// <summary>
    /// Gets or sets the maximum number of items per OpenSearch bulk indexing batch.
    /// </summary>
    public int BulkBatchSize { get; set; } = 500;

    /// <summary>
    /// Gets or sets the circuit breaker cooldown seconds after consecutive OpenSearch errors before retrying.
    /// </summary>
    public int CircuitBreakerCooldownSeconds { get; set; } = 30;

    /// <summary>
    /// Gets or sets the default maximum results returned to Jellyfin when query.Limit is not specified.
    /// </summary>
    public int DefaultMaxResults { get; set; } = 100;

    /// <summary>
    /// Gets or sets the number of primary shards when creating a new index.
    /// </summary>
    public int NumberOfShards { get; set; } = 1;

    /// <summary>
    /// Gets or sets the number of replica shards when creating a new index.
    /// </summary>
    public int NumberOfReplicas { get; set; } = 0;
}
