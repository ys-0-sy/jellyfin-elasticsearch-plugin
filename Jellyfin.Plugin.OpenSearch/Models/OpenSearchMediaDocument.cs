using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.OpenSearch.Models;

/// <summary>
/// Document indexed in OpenSearch representing a single Jellyfin library item.
/// </summary>
public sealed class OpenSearchMediaDocument
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("originalTitle")]
    public string? OriginalTitle { get; set; }

    [JsonPropertyName("sortName")]
    public string? SortName { get; set; }

    [JsonPropertyName("seriesName")]
    public string? SeriesName { get; set; }

    [JsonPropertyName("seasonName")]
    public string? SeasonName { get; set; }

    [JsonPropertyName("albumName")]
    public string? AlbumName { get; set; }

    [JsonPropertyName("artists")]
    public IReadOnlyList<string> Artists { get; set; } = [];

    [JsonPropertyName("albumArtists")]
    public IReadOnlyList<string> AlbumArtists { get; set; } = [];

    [JsonPropertyName("people")]
    public IReadOnlyList<string> People { get; set; } = [];

    [JsonPropertyName("overview")]
    public string? Overview { get; set; }

    [JsonPropertyName("tagline")]
    public string? Tagline { get; set; }

    [JsonPropertyName("genres")]
    public IReadOnlyList<string> Genres { get; set; } = [];

    [JsonPropertyName("tags")]
    public IReadOnlyList<string> Tags { get; set; } = [];

    [JsonPropertyName("studios")]
    public IReadOnlyList<string> Studios { get; set; } = [];

    [JsonPropertyName("productionYear")]
    public int? ProductionYear { get; set; }

    [JsonPropertyName("itemType")]
    public string ItemType { get; set; } = string.Empty;

    [JsonPropertyName("mediaType")]
    public string MediaType { get; set; } = string.Empty;

    [JsonPropertyName("parentId")]
    public string? ParentId { get; set; }

    /// <summary>
    /// Gets or sets all ancestor IDs up to the library root so subtree-scoped ParentId searches match nested items.
    /// </summary>
    [JsonPropertyName("ancestorIds")]
    public IReadOnlyList<string> AncestorIds { get; set; } = [];

    [JsonPropertyName("communityRating")]
    public float? CommunityRating { get; set; }

    [JsonPropertyName("dateCreated")]
    public DateTime? DateCreated { get; set; }

    [JsonPropertyName("dateModified")]
    public DateTime? DateModified { get; set; }

    [JsonPropertyName("isVirtualItem")]
    public bool IsVirtualItem { get; set; }

    [JsonPropertyName("isFolder")]
    public bool IsFolder { get; set; }

    [JsonPropertyName("providerIds")]
    public IReadOnlyList<string> ProviderIds { get; set; } = [];
}
