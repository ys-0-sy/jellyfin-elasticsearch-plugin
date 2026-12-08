using Jellyfin.Data.Enums;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Maps Jellyfin library entities into richly structured <see cref="OpenSearchMediaDocument"/> records.
/// </summary>
public sealed class MediaDocumentMapper : IMediaDocumentMapper
{
    private static readonly HashSet<BaseItemKind> NonSearchableKinds =
    [
        BaseItemKind.AggregateFolder,
        BaseItemKind.UserRootFolder,
        BaseItemKind.UserView,
        BaseItemKind.CollectionFolder,
        BaseItemKind.ManualPlaylistsFolder,
        BaseItemKind.PlaylistsFolder,
        BaseItemKind.BasePluginFolder
    ];

    private readonly ILibraryManager _libraryManager;

    public MediaDocumentMapper(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public bool ShouldIndex(BaseItem item, PluginConfiguration config)
    {
        if (item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Name))
        {
            return false;
        }

        if (!config.IndexVirtualItems && item.IsVirtualItem)
        {
            return false;
        }

        var kind = item.GetBaseItemKind();
        return !NonSearchableKinds.Contains(kind);
    }

    public OpenSearchMediaDocument Map(BaseItem item, IReadOnlyList<string>? preloadedPeople = null)
    {
        var kind = item.GetBaseItemKind();
        var ancestorIds = CollectAncestorIds(item);
        var people = preloadedPeople ?? LoadPeopleSafe(item);

        string? seriesName = null;
        string? seasonName = null;
        string? albumName = null;
        IReadOnlyList<string> artists = [];
        IReadOnlyList<string> albumArtists = [];

        switch (item)
        {
            case Episode episode:
                seriesName = NonEmpty(episode.SeriesName);
                seasonName = NonEmpty(episode.SeasonName);
                break;

            case Season season:
                seriesName = NonEmpty(season.SeriesName);
                break;

            case Audio audio:
                albumName = NonEmpty(audio.Album);
                artists = CleanStringList(audio.Artists);
                albumArtists = CleanStringList(audio.AlbumArtists);
                break;

            case MusicAlbum album:
                albumName = NonEmpty(album.Name);
                artists = CleanStringList(album.Artists);
                albumArtists = CleanStringList(album.AlbumArtists);
                if (albumArtists.Count == 0 && !string.IsNullOrWhiteSpace(album.AlbumArtist))
                {
                    albumArtists = [album.AlbumArtist.Trim()];
                }

                break;
        }

        var providerIds = new List<string>();
        if (item.ProviderIds is { Count: > 0 })
        {
            foreach (var kv in item.ProviderIds)
            {
                if (!string.IsNullOrWhiteSpace(kv.Value))
                {
                    var val = kv.Value.Trim();
                    providerIds.Add(val);
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        providerIds.Add($"{kv.Key.Trim()}:{val}");
                    }
                }
            }
        }

        return new OpenSearchMediaDocument
        {
            Id = item.Id.ToString("D"),
            Name = item.Name.Trim(),
            OriginalTitle = NonEmpty(item.OriginalTitle),
            SortName = NonEmpty(item.ForcedSortName) ?? NonEmpty(item.SortName),
            SeriesName = seriesName,
            SeasonName = seasonName,
            AlbumName = albumName,
            Artists = artists,
            AlbumArtists = albumArtists,
            People = people,
            Overview = NonEmpty(item.Overview),
            Tagline = NonEmpty(item.Tagline),
            Genres = CleanStringList(item.Genres),
            Tags = CleanStringList(item.Tags),
            Studios = CleanStringList(item.Studios),
            ProductionYear = item.ProductionYear,
            ItemType = kind.ToString(),
            MediaType = item.MediaType.ToString(),
            ParentId = item.ParentId != Guid.Empty ? item.ParentId.ToString("D") : null,
            AncestorIds = ancestorIds,
            CommunityRating = item.CommunityRating,
            DateCreated = item.DateCreated != default ? item.DateCreated.ToUniversalTime() : null,
            DateModified = item.DateModified != default ? item.DateModified.ToUniversalTime() : null,
            IsVirtualItem = item.IsVirtualItem,
            IsFolder = item.IsFolder,
            ProviderIds = providerIds
        };
    }

    private IReadOnlyList<string> LoadPeopleSafe(BaseItem item)
    {
        try
        {
            var people = _libraryManager.GetPeople(item);
            if (people is null || people.Count == 0)
            {
                return [];
            }

            return people
                .Select(p => p.Name?.Trim())
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static IReadOnlyList<string> CollectAncestorIds(BaseItem item)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddGuid(Guid g)
        {
            if (g != Guid.Empty && g != item.Id)
            {
                ids.Add(g.ToString("D"));
            }
        }

        AddGuid(item.ParentId);

        switch (item)
        {
            case Episode ep:
                AddGuid(ep.SeriesId);
                AddGuid(ep.SeasonId);
                AddGuid(ep.DisplayParentId);
                break;

            case Season season:
                AddGuid(season.SeriesId);
                AddGuid(season.DisplayParentId);
                break;

            case Audio audio:
                AddGuid(audio.DisplayParentId);
                if (audio.AlbumEntity is not null)
                {
                    AddGuid(audio.AlbumEntity.Id);
                }

                break;
        }

        try
        {
            foreach (var parent in item.GetParents())
            {
                if (parent is not null)
                {
                    AddGuid(parent.Id);
                }
            }
        }
        catch
        {
            // Ignore hierarchy traversal errors for detached/virtual items.
        }

        try
        {
            var top = item.GetTopParent();
            if (top is not null)
            {
                AddGuid(top.Id);
            }
        }
        catch
        {
            // Ignore when top parent is unavailable.
        }

        return ids.ToList();
    }

    private static string? NonEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IReadOnlyList<string> CleanStringList(IEnumerable<string>? values)
    {
        if (values is null)
        {
            return [];
        }

        return values
            .Select(v => v?.Trim())
            .Where(v => !string.IsNullOrEmpty(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Cast<string>()
            .ToList();
    }
}
