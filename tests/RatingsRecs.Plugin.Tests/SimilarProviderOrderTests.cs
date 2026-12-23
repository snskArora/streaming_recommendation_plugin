using System;
using Jellyfin.Plugin.RatingsRecs.Similar;
using MediaBrowser.Model.Entities;
using Xunit;

namespace RatingsRecs.Plugin.Tests;

public class SimilarProviderOrderTests
{
    private const string Ours = SimilarProviderOrder.ProviderName;
    private const string Local = "Local Genre/Tag";
    private const string Tmdb = "TheMovieDb";

    // Registration order on 12.4: plugins first, then MediaBrowser.Providers, then the server (docs/REVIEW.md PROV-2).
    private static readonly string[] Available = [Ours, Tmdb, Local];
    private static readonly string[] Locals = [Ours, Local];
    private static readonly string[] Remotes = [Tmdb];

    [Fact]
    public void Apply_EmptySettings_WritesTheWholeEffectiveOrder()
    {
        Assert.Equal(new[] { Ours, Tmdb, Local }, SimilarProviderOrder.Apply([], [], Available));
    }

    [Fact]
    public void Apply_PutsOursFirst_KeepingTheExistingOrder()
    {
        Assert.Equal(new[] { Ours, Local, Tmdb }, SimilarProviderOrder.Apply([Local, Tmdb], [Tmdb], Available));
    }

    [Fact]
    public void Apply_WithoutAnExplicitOrder_ListsEveryAvailableProvider()
    {
        // docs/REVIEW.md PROV-2: a provider missing from the order is moved to the top by the library editor.
        Assert.Equal(new[] { Ours, Local, Tmdb }, SimilarProviderOrder.Apply([], [Local], Available));
    }

    [Fact]
    public void Apply_MovesOursToTheTop()
    {
        Assert.Equal(new[] { Ours, Local, Tmdb }, SimilarProviderOrder.Apply([Local, "rate & RECOMMEND", Tmdb], [], Available));
    }

    [Fact]
    public void Apply_AlreadyFirstWithEveryProvider_ChangesNothing()
    {
        Assert.Null(SimilarProviderOrder.Apply([Ours, Local, Tmdb], [], Available));
    }

    [Fact]
    public void Apply_NullArrays_AreTreatedAsEmpty()
    {
        Assert.Equal(new[] { Ours }, SimilarProviderOrder.Apply(null, null, []));
    }

    [Fact]
    public void FirstProvider_EditorMovedTmdbOnTopAndEnabledIt_IsNotOurs()
    {
        Assert.Equal(Tmdb, SimilarProviderOrder.FirstProvider([Tmdb, Ours, Local], [Tmdb, Local], Locals, Remotes));
    }

    [Fact]
    public void FirstProvider_RemoteOnTopButNotEnabled_IsOurs()
    {
        Assert.Equal(Ours, SimilarProviderOrder.FirstProvider([Tmdb, Ours, Local], [Local], Locals, Remotes));
    }

    [Fact]
    public void FirstProvider_LocalAboveUs_IsThatLocal()
    {
        Assert.Equal(Local, SimilarProviderOrder.FirstProvider([], [Local], Locals, Remotes));
    }

    [Fact]
    public void FirstProvider_NoTypeOptions_IsTheFirstRegisteredLocal()
    {
        // docs/REVIEW.md PROV-8: without TypeOptions every provider ranks the same and the locals come first.
        Assert.Equal(Ours, SimilarProviderOrder.FirstProvider(null, null, Locals, Remotes));
    }

    [Theory]
    [InlineData(CollectionTypeOptions.movies, new[] { "Movie" })]
    [InlineData(CollectionTypeOptions.tvshows, new[] { "Series" })]
    [InlineData(CollectionTypeOptions.mixed, new[] { "Movie", "Series" })]
    [InlineData(null, new[] { "Movie", "Series" })]
    [InlineData(CollectionTypeOptions.music, new string[0])]
    [InlineData(CollectionTypeOptions.boxsets, new string[0])]
    public void ItemTypes_FollowTheLibraryType(CollectionTypeOptions? type, string[] expected)
    {
        Assert.Equal(expected, SimilarProviderOrder.ItemTypes(type));
    }
}
