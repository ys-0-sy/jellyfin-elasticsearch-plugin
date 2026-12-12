using Jellyfin.Data.Enums;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// The item kinds the plugin writes to the search index. Full reindex and realtime sync share this list
/// so that both paths index the same set of items.
/// </summary>
internal static class IndexableItemKinds
{
    /// <summary>
    /// Gets the indexable item kinds, in the order the full reindex queries them.
    /// </summary>
    /// <remarks>
    /// Genre, MusicGenre and Studio are "items by name" like Person. Jellyfin passes them to search
    /// providers through <c>/Search/Hints</c> (IncludeGenres / IncludeStudios) and through
    /// <c>/Items?searchTerm=...&amp;includeItemTypes=Genre,Studio</c>.
    /// </remarks>
    public static readonly BaseItemKind[] All =
    [
        BaseItemKind.Movie,
        BaseItemKind.Series,
        BaseItemKind.Season,
        BaseItemKind.Episode,
        BaseItemKind.Audio,
        BaseItemKind.MusicAlbum,
        BaseItemKind.MusicArtist,
        BaseItemKind.MusicVideo,
        BaseItemKind.BoxSet,
        BaseItemKind.Playlist,
        BaseItemKind.Book,
        BaseItemKind.AudioBook,
        BaseItemKind.Video,
        BaseItemKind.Photo,
        BaseItemKind.PhotoAlbum,
        BaseItemKind.Person,
        BaseItemKind.Genre,
        BaseItemKind.MusicGenre,
        BaseItemKind.Studio,
        BaseItemKind.Channel,
        BaseItemKind.LiveTvChannel,
        BaseItemKind.LiveTvProgram,
        BaseItemKind.Program,
        BaseItemKind.Recording,
        BaseItemKind.Trailer
    ];

    private static readonly HashSet<BaseItemKind> Lookup = [.. All];

    /// <summary>
    /// Returns whether items of the given kind belong in the search index.
    /// </summary>
    /// <param name="kind">The item kind.</param>
    /// <returns><c>true</c> if the kind is indexed.</returns>
    public static bool Contains(BaseItemKind kind) => Lookup.Contains(kind);
}
