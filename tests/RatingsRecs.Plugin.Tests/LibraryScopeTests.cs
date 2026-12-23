using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Libraries;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using Jellyfin.Plugin.RatingsRecs.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Xunit;

namespace RatingsRecs.Plugin.Tests;

// Only the libraries ticked in the settings are used: nothing from another library reaches ratings, lists or the engine.
public sealed class LibraryScopeTests
{
    private static readonly Guid Movies = Guid.NewGuid();
    private static readonly Guid Trips = Guid.NewGuid();

    private readonly User _user = new("viewer", "Jellyfin.Server.Implementations.Users.DefaultAuthenticationProvider", "Jellyfin.Server.Implementations.Users.DefaultPasswordResetProvider");
    private readonly Movie _film = new() { Id = Guid.NewGuid(), Name = "Film" };
    private readonly Movie _trip = new() { Id = Guid.NewGuid(), Name = "Trip" };
    private readonly Series _show = new() { Id = Guid.NewGuid(), Name = "Show" };
    private readonly Series _tripShow = new() { Id = Guid.NewGuid(), Name = "Trip show" };
    private readonly BoxSet _boxSet = new() { Id = Guid.NewGuid(), Name = "Quiz picks" };
    private readonly Episode _episode;
    private readonly Episode _tripEpisode;
    private readonly FixedConfig _config = new();
    private readonly TaggedLibrary _inner;
    private readonly LibraryScope _scope;
    private readonly ScopedLibraryGateway _library;

    public LibraryScopeTests()
    {
        _episode = new Episode { Id = Guid.NewGuid(), Name = "E1", SeriesId = _show.Id };
        _tripEpisode = new Episode { Id = Guid.NewGuid(), Name = "T1", SeriesId = _tripShow.Id };
        _inner = new TaggedLibrary(new Dictionary<BaseItem, Guid>
        {
            [_film] = Movies,
            [_show] = Movies,
            [_episode] = Movies,
            [_trip] = Trips,
            [_tripShow] = Trips,
            [_tripEpisode] = Trips,
            [_boxSet] = Guid.NewGuid(),
        });
        _scope = new LibraryScope(_inner, _config);
        _library = new ScopedLibraryGateway(_inner, _scope);
    }

    [Fact]
    public void NoLibrarySelected_NothingIsFiltered_ButTheScopeIsNotActive()
    {
        Assert.False(_scope.Active);
        Assert.True(_library.IsVisible(_trip, _user));
        Assert.Equal(2, _library.GetItems(_user, [BaseItemKind.Movie]).Count);
        Assert.Equal(0, _inner.LibraryLookups);
    }

    [Fact]
    public void SelectedLibrary_ListsOnlyItsItems()
    {
        Select(Movies);

        Assert.True(_scope.Active);
        Assert.Equal([_film.Id, _show.Id], _library.GetItems(_user, RateableItems.Kinds).Select(i => i.Id).ToArray());
        Assert.Equal([_episode.Id], _library.GetItems(null, [BaseItemKind.Episode]).Select(i => i.Id).ToArray());
    }

    [Fact]
    public void ItemsOutsideTheSelection_AreNotVisible()
    {
        Select(Movies);

        Assert.True(_library.IsVisible(_film, _user));
        Assert.False(_library.IsVisible(_trip, _user));
        Assert.False(_library.IsVisible(_tripEpisode, _user));
        Assert.Same(_trip, _library.GetItem(_trip.Id));
    }

    [Fact]
    public void Collections_AreNeverFiltered()
    {
        Select(Movies);

        Assert.Single(_library.GetItems(_user, [BaseItemKind.BoxSet]));
        Assert.True(_library.IsVisible(_boxSet, _user));
    }

    [Fact]
    public void LibraryIds_MatchWithOrWithoutDashes()
    {
        _config.Current.IncludedLibraryIds = [Movies.ToString("D").ToUpperInvariant()];

        Assert.True(_scope.Includes(_film));
        Assert.False(_scope.Includes(_trip));
    }

    [Fact]
    public void Episodes_AreLookedUpOncePerSeries()
    {
        Select(Movies);
        var episodes = Enumerable.Range(0, 20).Select(i => (BaseItem)new Episode { Id = Guid.NewGuid(), Name = "E" + i, SeriesId = _show.Id }).ToList();
        var inner = new TaggedLibrary(episodes.ToDictionary(e => e, _ => Movies));
        var library = new ScopedLibraryGateway(inner, new LibraryScope(inner, _config));

        Assert.Equal(20, library.GetItems(null, [BaseItemKind.Episode]).Count);
        Assert.Equal(1, inner.LibraryLookups);
    }

    [Fact]
    public void ChangingTheSelection_RecomputesEveryUser()
    {
        var after = new PluginConfiguration { IncludedLibraryIds = [Movies.ToString("N")] };

        Assert.True(RecomputeScheduler.AffectsRecommendations(new PluginConfiguration(), after));
    }

    private void Select(params Guid[] libraries) => _config.Current.IncludedLibraryIds = libraries.Select(id => id.ToString("N")).ToArray();

    private sealed class FixedConfig : IPluginConfigProvider
    {
        public PluginConfiguration Current { get; } = new();
    }

    private sealed class TaggedLibrary(Dictionary<BaseItem, Guid> items) : ILibraryGateway
    {
        public int LibraryLookups { get; private set; }

        public BaseItem? GetItem(Guid id) => items.Keys.FirstOrDefault(i => i.Id == id);

        public IReadOnlyList<BaseItem> GetItems(User? user, IReadOnlyList<BaseItemKind> kinds, bool? isFavorite = null, bool? isPlayed = null, bool? isResumable = null, bool withUserData = true)
            => items.Keys.Where(i => kinds.Contains(i.GetBaseItemKind())).ToList();

        public bool IsVisible(BaseItem item, User user) => true;

        public IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> GetPeople(IReadOnlyList<BaseItem> items) => new Dictionary<Guid, IReadOnlyList<PersonInfo>>();

        public IReadOnlyList<Guid> GetLibraryIds(BaseItem item)
        {
            LibraryLookups++;
            return [items[item]];
        }
    }
}
