using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using RatingsRecs.Plugin.Tests.Support;
using Xunit;

namespace RatingsRecs.Plugin.Tests;

// docs/REVIEW.md UDS-5: a Favourite turned on by a +3 goes away with the +3; one that was there before stays.
public sealed class FavoriteByPluginTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly User _user = new("viewer", "Jellyfin.Server.Implementations.Users.DefaultAuthenticationProvider", "Jellyfin.Server.Implementations.Users.DefaultPasswordResetProvider");
    private readonly Movie _movie = new() { Id = Guid.NewGuid(), Name = "Film" };
    private readonly MemoryUserData _userData = new();
    private readonly RatingStore _store;
    private readonly RatingsService _service;

    public FavoriteByPluginTests()
    {
        _store = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, TimeProvider.System);
        var config = new FixedConfig();
        var mirror = new NativeMirror(_userData, new SelfWriteGuard(), config, NullLogger<NativeMirror>.Instance);
        _service = new RatingsService(_store, mirror, new OneItemLibrary(_movie), TimeProvider.System, config, NullLogger<RatingsService>.Instance);
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void RemovingAnAmazingThatSetTheFavourite_TurnsItOff()
    {
        _service.Set(_user, _movie.Id, RatingLevels.Amazing, out _);
        Assert.True(_userData.Data.IsFavorite);

        _service.Remove(_user, _movie.Id);

        Assert.False(_userData.Data.IsFavorite);
    }

    [Fact]
    public void LoweringAnAmazingThatSetTheFavourite_TurnsItOff()
    {
        _service.Set(_user, _movie.Id, RatingLevels.Amazing, out _);
        _service.Set(_user, _movie.Id, RatingLevels.Amazing, out _);

        _service.Set(_user, _movie.Id, RatingLevels.Good, out _);

        Assert.False(_userData.Data.IsFavorite);
        Assert.False(_store.Get(_user.Id, _movie.Id)!.FavoriteByPlugin);
    }

    [Fact]
    public void OkayOkay_LeavesTheUsersHeart_DislikeClearsIt()
    {
        _userData.Data.IsFavorite = true;

        _service.Set(_user, _movie.Id, RatingLevels.Watchable, out _);
        Assert.True(_userData.Data.IsFavorite);
        Assert.Equal(5, _userData.Data.Rating);

        _service.Set(_user, _movie.Id, RatingLevels.Hate, out _);
        Assert.False(_userData.Data.IsFavorite);
    }

    [Fact]
    public void AFavouriteFromBeforeTheRating_Stays()
    {
        _userData.Data.IsFavorite = true;
        _service.Set(_user, _movie.Id, RatingLevels.Amazing, out _);

        _service.Set(_user, _movie.Id, RatingLevels.Good, out _);
        Assert.True(_userData.Data.IsFavorite);

        _service.Remove(_user, _movie.Id);
        Assert.True(_userData.Data.IsFavorite);
    }

    // docs/REVIEW-2.md B-1: once the user took the heart away in another app, a heart put back is the user's own.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeartTakenAwayAndPutBackElsewhere_StaysWhenTheAmazingIsLowered(bool ruleEnabled)
    {
        _service.Set(_user, _movie.Id, RatingLevels.Amazing, out _);

        _userData.Data.IsFavorite = false;
        ImplicitFavoriteRule.Apply(_store, _user.Id, _movie.Id, "Movie", isFavorite: false, enabled: ruleEnabled);
        _userData.Data.IsFavorite = true;
        ImplicitFavoriteRule.Apply(_store, _user.Id, _movie.Id, "Movie", isFavorite: true, enabled: ruleEnabled);

        _service.Set(_user, _movie.Id, RatingLevels.Good, out _);

        Assert.True(_userData.Data.IsFavorite);
        Assert.Equal(RatingLevels.Good, _store.Get(_user.Id, _movie.Id)!.Value);
    }

    // docs/REVIEW-2.md B-2: an import follows the same rule as a rating given on the item's page.
    [Fact]
    public void ImportOfANewerAmazing_KeepsTheHeartThePluginOwns()
    {
        _service.Set(_user, _movie.Id, RatingLevels.Amazing, out _);

        _service.ImportCsv(_user, Csv(RatingLevels.Amazing));
        _service.Remove(_user, _movie.Id);

        Assert.False(_userData.Data.IsFavorite);
    }

    [Fact]
    public void ImportLoweringAnAmazing_TurnsTheHeartOff()
    {
        _service.Set(_user, _movie.Id, RatingLevels.Amazing, out _);

        _service.ImportCsv(_user, Csv(RatingLevels.Good));

        Assert.Equal(RatingLevels.Good, _store.Get(_user.Id, _movie.Id)!.Value);
        Assert.False(_userData.Data.IsFavorite);
    }

    [Fact]
    public void ImportedAmazing_OwnsTheHeartItTurnedOn()
    {
        _service.ImportCsv(_user, Csv(RatingLevels.Amazing));
        Assert.True(_userData.Data.IsFavorite);

        _service.Remove(_user, _movie.Id);

        Assert.False(_userData.Data.IsFavorite);
    }

    // docs/REVIEW-2.md B-3: "copy to seasons" follows the same rule as a rating given on the item's page.
    [Fact]
    public void CopiedAmazing_OwnsTheHeartItTurnedOnOnTheSeason()
    {
        var series = new MediaBrowser.Controller.Entities.TV.Series { Id = Guid.NewGuid(), Name = "Show" };
        var season = new MediaBrowser.Controller.Entities.TV.Season { Id = Guid.NewGuid(), Name = "Season 1", SeriesId = series.Id };
        var config = new FixedConfig();
        config.Current.SeriesRatingMode = "Both";
        var mirror = new NativeMirror(_userData, new SelfWriteGuard(), config, NullLogger<NativeMirror>.Instance);
        var service = new RatingsService(_store, mirror, new ItemsLibrary(series, season), TimeProvider.System, config, NullLogger<RatingsService>.Instance);
        _userData.Data.IsFavorite = true;
        service.Set(_user, series.Id, RatingLevels.Amazing, out _);
        _userData.Data.IsFavorite = false;

        Assert.Equal(RatingOutcome.Ok, service.CopySeriesRatingToSeasons(_user, series.Id, out var copied));
        Assert.Equal(1, copied);
        Assert.True(_userData.Data.IsFavorite);

        service.Remove(_user, season.Id);

        Assert.False(_userData.Data.IsFavorite);
    }

    [Fact]
    public void TheFlagSurvivesAReload()
    {
        _service.Set(_user, _movie.Id, RatingLevels.Amazing, out _);

        var reloaded = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, TimeProvider.System);

        Assert.True(reloaded.Get(_user.Id, _movie.Id)!.FavoriteByPlugin);
    }

    [Fact]
    public void HeartRemovedWhileTheRuleIsOff_StillRemovesTheImplicitRating()
    {
        ImplicitFavoriteRule.Apply(_store, _user.Id, _movie.Id, "Movie", isFavorite: true, enabled: true);

        Assert.True(ImplicitFavoriteRule.Apply(_store, _user.Id, _movie.Id, "Movie", isFavorite: false, enabled: false));
        Assert.Null(_store.Get(_user.Id, _movie.Id));
    }

    // A rating dated a minute from now: newer than the one already stored.
    private string Csv(int value)
    {
        var when = DateTime.UtcNow.AddMinutes(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        return "itemId,itemType,value,source,createdUtc,updatedUtc\n"
            + _movie.Id.ToString("D") + ",Movie," + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + RatingSources.Explicit + "," + when + "," + when + "\n";
    }

    private sealed class MemoryUserData : IUserDataGateway
    {
        public UserItemData Data { get; } = new() { Key = "k" };

        public UserItemData? Get(User user, BaseItem item) => Data;

        public void Save(User user, BaseItem item, UserItemData data, UserDataSaveReason reason)
        {
        }
    }

    private sealed class OneItemLibrary(BaseItem only) : ILibraryGateway
    {
        public BaseItem? GetItem(Guid id) => id == only.Id ? only : null;

        public IReadOnlyList<BaseItem> GetItems(User? user, IReadOnlyList<BaseItemKind> kinds, bool? isFavorite = null, bool? isPlayed = null, bool? isResumable = null, bool withUserData = true) => [only];

        public bool IsVisible(BaseItem item, User user) => true;

        public IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> GetPeople(IReadOnlyList<BaseItem> items) => new Dictionary<Guid, IReadOnlyList<PersonInfo>>();

        public IReadOnlyList<Guid> GetLibraryIds(BaseItem item) => [];
    }

    private sealed class ItemsLibrary(params BaseItem[] all) : ILibraryGateway
    {
        public BaseItem? GetItem(Guid id) => Array.Find(all, i => i.Id == id);

        public IReadOnlyList<BaseItem> GetItems(User? user, IReadOnlyList<BaseItemKind> kinds, bool? isFavorite = null, bool? isPlayed = null, bool? isResumable = null, bool withUserData = true)
            => Array.FindAll(all, i => kinds.Contains(i.GetBaseItemKind()));

        public bool IsVisible(BaseItem item, User user) => true;

        public IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> GetPeople(IReadOnlyList<BaseItem> items) => new Dictionary<Guid, IReadOnlyList<PersonInfo>>();

        public IReadOnlyList<Guid> GetLibraryIds(BaseItem item) => [];
    }

    private sealed class FixedConfig : IPluginConfigProvider
    {
        public PluginConfiguration Current { get; } = new() { AmazingSetsFavorite = true };
    }
}
