using Jellyfin.Data.Enums;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using Xunit;

namespace Jellyfin.Plugin.OpenSearch.Tests;

public class IndexableItemKindsTests
{
    [Theory]
    [InlineData(BaseItemKind.Genre)]
    [InlineData(BaseItemKind.MusicGenre)]
    [InlineData(BaseItemKind.Studio)]
    [InlineData(BaseItemKind.Person)]
    [InlineData(BaseItemKind.Movie)]
    public void FullReindexQuery_IncludesKind(BaseItemKind kind)
    {
        var query = OpenSearchIndexService.BuildBaseQuery(new PluginConfiguration(), startIndex: 0, limit: 100);

        Assert.Contains(kind, query.IncludeItemTypes);
    }

    [Fact]
    public void ShouldIndex_AcceptsGenreMusicGenreAndStudioItems()
    {
        var mapper = new MediaDocumentMapper(null!);
        var config = new PluginConfiguration();

        Assert.True(mapper.ShouldIndex(new Genre { Id = Guid.NewGuid(), Name = "アニメーション" }, config));
        Assert.True(mapper.ShouldIndex(new MusicGenre { Id = Guid.NewGuid(), Name = "J-Pop" }, config));
        Assert.True(mapper.ShouldIndex(new Studio { Id = Guid.NewGuid(), Name = "スタジオジブリ" }, config));
        Assert.True(mapper.ShouldIndex(new Movie { Id = Guid.NewGuid(), Name = "千と千尋の神隠し" }, config));
    }

    [Fact]
    public void ShouldIndex_RejectsKindsTheFullReindexDoesNotQuery()
    {
        var mapper = new MediaDocumentMapper(null!);
        var config = new PluginConfiguration();

        Assert.False(mapper.ShouldIndex(new Folder { Id = Guid.NewGuid(), Name = "Movies" }, config));
        Assert.False(mapper.ShouldIndex(new CollectionFolder { Id = Guid.NewGuid(), Name = "Movies" }, config));
        Assert.False(mapper.ShouldIndex(new Year { Id = Guid.NewGuid(), Name = "2001" }, config));
    }

    [Fact]
    public void Map_StudioItem_UsesStudioItemTypeAndName()
    {
        var mapper = new MediaDocumentMapper(null!);
        // ForcedSortName keeps BaseItem.SortName from reaching the server configuration, which tests lack.
        var studio = new Studio { Id = Guid.NewGuid(), Name = " スタジオジブリ ", ForcedSortName = "スタジオジブリ" };

        var doc = mapper.Map(studio, preloadedPeople: []);

        Assert.Equal("Studio", doc.ItemType);
        Assert.Equal("スタジオジブリ", doc.Name);
        Assert.Equal(studio.Id.ToString("D"), doc.Id);
    }
}
