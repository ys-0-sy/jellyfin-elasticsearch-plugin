using Jellyfin.Plugin.OpenSearch.Configuration;

namespace Jellyfin.Plugin.OpenSearch.Models;

/// <summary>
/// Status DTO returned by the plugin admin API. Never contains raw secrets.
/// </summary>
public sealed class OpenSearchStatusDto
{
    public bool Enabled { get; set; }

    public string OpenSearchUrl { get; set; } = string.Empty;

    public string IndexName { get; set; } = string.Empty;

    public OpenSearchAuthMode AuthMode { get; set; }

    public bool HasActiveCredentials { get; set; }

    public string CredentialSource { get; set; } = "None";

    public bool Connected { get; set; }

    public string? ClusterName { get; set; }

    public string? OpenSearchVersion { get; set; }

    public bool HasKuromojiPlugin { get; set; }

    public bool IndexExists { get; set; }

    public string? BackingIndexName { get; set; }

    public long IndexedDocumentCount { get; set; }

    public long StoreSizeBytes { get; set; }

    public bool IsReindexing { get; set; }

    public double ReindexProgress { get; set; }

    public DateTime? LastReindexUtc { get; set; }

    public bool CircuitBreakerOpen { get; set; }

    public DateTime? CircuitBreakerResetUtc { get; set; }

    public string? ErrorMessage { get; set; }
}

/// <summary>
/// Request payload for testing an OpenSearch connection with optional ephemeral credentials (never persisted).
/// </summary>
public sealed class TestConnectionRequest
{
    public string? OpenSearchUrl { get; set; }

    public OpenSearchAuthMode? AuthMode { get; set; }

    public bool? IgnoreCertificateErrors { get; set; }

    public string? Username { get; set; }

    public string? Password { get; set; }

    public string? Token { get; set; }
}

/// <summary>
/// Request payload for setting in-memory runtime credentials (cleared on restart, never written to disk).
/// </summary>
public sealed class RuntimeCredentialsRequest
{
    public string? Username { get; set; }

    public string? Password { get; set; }

    public string? Token { get; set; }
}

/// <summary>
/// Single preview hit returned by the admin search preview endpoint.
/// </summary>
public sealed class SearchPreviewHitDto
{
    public Guid ItemId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string ItemType { get; set; } = string.Empty;

    public int? ProductionYear { get; set; }

    public float Score { get; set; }
}

/// <summary>
/// Response DTO for the admin search preview endpoint.
/// </summary>
public sealed class SearchPreviewResponseDto
{
    public string Query { get; set; } = string.Empty;

    public long OpenSearchTookMs { get; set; }

    public long TotalElapsedMs { get; set; }

    public long TotalHits { get; set; }

    public IReadOnlyList<SearchPreviewHitDto> Hits { get; set; } = [];
}
