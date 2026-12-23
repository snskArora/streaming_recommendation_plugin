using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using Jellyfin.Plugin.RatingsRecs.Recommendations;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using RatingsRecs.Plugin.Tests.Support;
using Xunit;

namespace RatingsRecs.Plugin.Tests;

// docs/REVIEW.md QUAL-10: every presenter path asks the library gateway whether the user may see an item (parental
// control, library access), so an item hidden after the computation never reaches the user.
public sealed class PresenterVisibilityTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly User _user = new("viewer", "Jellyfin.Server.Implementations.Users.DefaultAuthenticationProvider", "Jellyfin.Server.Implementations.Users.DefaultPasswordResetProvider");
    private readonly Movie _liked = new() { Id = Guid.NewGuid(), Name = "Liked", Genres = ["Drama"], Studios = ["North"] };
    private readonly Movie _hidden = new() { Id = Guid.NewGuid(), Name = "Hidden", Genres = ["Drama"], Studios = ["North"] };
    private readonly Movie _shown = new() { Id = Guid.NewGuid(), Name = "Shown", Genres = ["Drama"], Studios = ["North"] };
    private readonly Movie _watchedHidden = new() { Id = Guid.NewGuid(), Name = "WatchedHidden", Genres = ["War"] };
    private readonly Movie _watchedShown = new() { Id = Guid.NewGuid(), Name = "WatchedShown", Genres = ["War"] };
    private readonly HidingLibrary _library;
    private readonly RatingStore _store;
    private readonly FixedConfig _config = new();
    private readonly RecommendationPresenter _presenter;
    private readonly RecommendationService _service;

    public PresenterVisibilityTests()
    {
        _library = new HidingLibrary([_liked, _hidden, _shown, _watchedHidden, _watchedShown], [_watchedHidden, _watchedShown]);
        _store = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, TimeProvider.System);
        var store = _store;
        store.SetExplicit(_user.Id, _liked.Id, "Movie", RatingLevels.Amazing);
        var config = _config;
        var service = new RecommendationService(new OneUser(_user), store, new LibrarySnapshotBuilder(_library, new NullUserData()), new ProfileItemCache(System.IO.Path.Combine(_dir.Path, "profile-items.json"), NullLogger<ProfileItemCache>.Instance), config, TimeProvider.System, NullLogger<RecommendationService>.Instance);
        service.ComputeAllAsync(null, CancellationToken.None).GetAwaiter().GetResult();
        _service = service;
        var scheduler = new RecomputeScheduler(service, store, null!, NullLogger<RecomputeScheduler>.Instance);
        _presenter = new RecommendationPresenter(service, scheduler, _library, new NullUserData(), store, IdDtos.Create(), config);

        // Hidden after the computation, e.g. by a parental rating or a library taken away.
        _library.Hidden.Add(_hidden.Id);
        _library.Hidden.Add(_watchedHidden.Id);
    }

    public void Dispose()
    {
        _service.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void Recommendations_LeaveOutHiddenItems()
    {
        var ids = _presenter.Recommendations(_user, 50, 0, null).Items.Select(i => i.Id).ToList();
        Assert.Contains(_shown.Id, ids);
        Assert.DoesNotContain(_hidden.Id, ids);
    }

    [Fact]
    public void RateThese_LeavesOutHiddenItems()
    {
        var ids = _presenter.RateThese(_user, 50).Items.Select(i => i.Id).ToList();
        Assert.Contains(_watchedShown.Id, ids);
        Assert.DoesNotContain(_watchedHidden.Id, ids);
    }

    [Fact]
    public void Similar_LeavesOutHiddenItems_AndAnswersNothingForAHiddenSource()
    {
        var ids = _presenter.Similar(_user, _liked.Id, 50)!.Items.Select(i => i.Id).ToList();
        Assert.Contains(_shown.Id, ids);
        Assert.DoesNotContain(_hidden.Id, ids);
        Assert.Null(_presenter.Similar(_user, _hidden.Id, 50));
    }

    [Fact]
    public void ProviderItems_LeaveOutHiddenItems()
    {
        var ids = _presenter.ProviderItems(_user, _liked, 50, null)!.Select(i => i.Id).ToList();
        Assert.Contains(_shown.Id, ids);
        Assert.DoesNotContain(_hidden.Id, ids);
    }

    [Fact]
    public void OkayOkayGivenAfterTheComputation_StaysInSimilar_DislikeDoesNot()
    {
        _store.SetExplicit(_user.Id, _shown.Id, "Movie", RatingLevels.Watchable);
        Assert.Contains(_shown.Id, _presenter.Similar(_user, _liked.Id, 50)!.Items.Select(i => i.Id));
        Assert.Contains(_shown.Id, _presenter.ProviderItems(_user, _liked, 50, null)!.Select(i => i.Id));
        Assert.Contains(_shown.Id, _presenter.ReorderByTaste(_user, [_shown.Id])!);

        _store.SetExplicit(_user.Id, _shown.Id, "Movie", RatingLevels.Hate);
        Assert.DoesNotContain(_shown.Id, _presenter.Similar(_user, _liked.Id, 50)!.Items.Select(i => i.Id));
        Assert.DoesNotContain(_shown.Id, _presenter.ReorderByTaste(_user, [_shown.Id])!);
    }

    [Fact]
    public async Task NoLibrarySelected_NothingIsRecommended()
    {
        _config.Current.IncludedLibraryIds = [];
        await _service.ComputeAllAsync(null, CancellationToken.None);

        Assert.Empty(_presenter.Recommendations(_user, 50, 0, null).Items);
        Assert.Empty(_presenter.RateThese(_user, 50).Items);
        Assert.Empty(_presenter.Similar(_user, _liked.Id, 50)?.Items ?? []);
        Assert.Empty(_presenter.ProviderItems(_user, _liked, 50, null) ?? []);
    }

    [Fact]
    public void OkayOkayWithANegativeConfiguredScore_IsLeftOutOfSimilar()
    {
        _config.Current.ValueWatchable = -1;
        _store.SetExplicit(_user.Id, _shown.Id, "Movie", RatingLevels.Watchable);

        Assert.DoesNotContain(_shown.Id, _presenter.Similar(_user, _liked.Id, 50)!.Items.Select(i => i.Id));
    }

    private sealed class HidingLibrary(IReadOnlyList<BaseItem> all, IReadOnlyList<BaseItem> played) : ILibraryGateway
    {
        public HashSet<Guid> Hidden { get; } = [];

        public BaseItem? GetItem(Guid id) => all.FirstOrDefault(i => i.Id == id);

        public IReadOnlyList<BaseItem> GetItems(User? user, IReadOnlyList<BaseItemKind> kinds, bool? isFavorite = null, bool? isPlayed = null, bool? isResumable = null, bool withUserData = true)
        {
            if (isFavorite is not null || isResumable is not null)
            {
                return [];
            }

            return (isPlayed == true ? played : all).Where(i => kinds.Contains(i.GetBaseItemKind())).ToList();
        }

        public bool IsVisible(BaseItem item, User user) => !Hidden.Contains(item.Id);

        public IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> GetPeople(IReadOnlyList<BaseItem> items) => new Dictionary<Guid, IReadOnlyList<PersonInfo>>();

        public IReadOnlyList<Guid> GetLibraryIds(BaseItem item) => [];
    }

    private sealed class OneUser(User user) : IUserGateway
    {
        public User? GetUser(Guid id) => id == user.Id ? user : null;

        public IReadOnlyList<User> GetUsers() => [user];

        public bool IsAdministrator(User user) => false;
    }

    private sealed class NullUserData : IUserDataGateway
    {
        public UserItemData? Get(User user, BaseItem item) => null;

        public void Save(User user, BaseItem item, UserItemData data, UserDataSaveReason reason)
        {
        }
    }

    private sealed class FixedConfig : IPluginConfigProvider
    {
        public PluginConfiguration Current { get; } = new() { IncludedLibraryIds = ["library"] };
    }

    // IDtoService differs between 10.11 and 12: a proxy answers GetBaseItemDtos with the ids only, on both.
#pragma warning disable CA1852 // DispatchProxy derives from it at run time.
    internal class IdDtos : DispatchProxy
#pragma warning restore CA1852
    {
        public static IDtoService Create() => DispatchProxy.Create<IDtoService, IdDtos>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDtoService.GetBaseItemDtos) && args?[0] is IEnumerable<BaseItem> items)
            {
                return items.Select(i => new BaseItemDto { Id = i.Id, Name = i.Name }).ToList();
            }

            throw new NotSupportedException(targetMethod?.Name);
        }
    }
}
