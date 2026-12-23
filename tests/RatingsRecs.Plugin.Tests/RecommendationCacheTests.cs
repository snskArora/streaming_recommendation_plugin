using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using Jellyfin.Plugin.RatingsRecs.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using RatingsRecs.Plugin.Tests.Support;
using Xunit;

namespace RatingsRecs.Plugin.Tests;

// docs/REVIEW.md PERF-4: recommendations of deleted users must not stay in memory.
public sealed class RecommendationCacheTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task ComputeAll_DropsUsersThatNoLongerExist()
    {
        var kept = NewUser("kept");
        var deleted = NewUser("deleted");
        var users = new Users([kept, deleted]);
        var library = new ListLibrary([new Movie { Id = Guid.NewGuid(), Name = "Film", Genres = ["Drama"] }]);
        var store = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, TimeProvider.System);
        var service = new RecommendationService(users, store, new LibrarySnapshotBuilder(library, new NullUserData()), new ProfileItemCache(System.IO.Path.Combine(_dir.Path, "profile-items.json"), NullLogger<ProfileItemCache>.Instance), new FixedConfig(), TimeProvider.System, NullLogger<RecommendationService>.Instance);

        await service.ComputeAllAsync(null, CancellationToken.None);
        Assert.NotNull(service.Get(deleted.Id));

        users.List.Remove(deleted);
        await service.ComputeAllAsync(null, CancellationToken.None);

        Assert.Null(service.Get(deleted.Id));
        Assert.NotNull(service.Get(kept.Id));
    }

    [Fact]
    public async Task RatingOfADeletedItem_StillShapesTheProfileAfterARestart()
    {
        // docs/REVIEW.md ENG-2 / DESIGN 6.4.
        var user = NewUser("viewer");
        var gone = new Movie { Id = Guid.NewGuid(), Name = "Gone", Genres = ["Drama"] };
        var candidate = new Movie { Id = Guid.NewGuid(), Name = "Cand", Genres = ["Drama"] };
        var other = new Movie { Id = Guid.NewGuid(), Name = "Other", Genres = ["War"] };
        var items = new List<BaseItem> { gone, candidate, other };
        var store = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, TimeProvider.System);
        store.SetExplicit(user.Id, gone.Id, "Movie", RatingLevels.Amazing);
        RecommendationService NewService() => new(new Users([user]), store, new LibrarySnapshotBuilder(new ListLibrary(items), new NullUserData()), new ProfileItemCache(System.IO.Path.Combine(_dir.Path, "profile-items.json"), NullLogger<ProfileItemCache>.Instance), new FixedConfig(), TimeProvider.System, NullLogger<RecommendationService>.Instance);

        await NewService().ComputeAllAsync(null, CancellationToken.None);
        items.Remove(gone);
        var afterRestart = NewService();
        await afterRestart.ComputeAllAsync(null, CancellationToken.None);

        var ranked = afterRestart.Get(user.Id)!.Ranked;
        Assert.DoesNotContain(ranked, i => i.ItemId == gone.Id);
        Assert.True(ranked.Single(i => i.ItemId == candidate.Id).RawTaste > 0);
    }

    // docs/REVIEW.md UDS-8: a failed on-demand computation must not leave the user on "Computing" forever.
    [Fact]
    public async Task EnsureComputed_RetriesAfterAFailedComputation()
    {
        var user = NewUser("viewer");
        var users = new Users([user]) { FailuresLeft = 1 };
        var library = new ListLibrary([new Movie { Id = Guid.NewGuid(), Name = "Film", Genres = ["Drama"] }]);
        var store = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, TimeProvider.System);
        var service = new RecommendationService(users, store, new LibrarySnapshotBuilder(library, new NullUserData()), new ProfileItemCache(System.IO.Path.Combine(_dir.Path, "profile-items.json"), NullLogger<ProfileItemCache>.Instance), new FixedConfig(), TimeProvider.System, NullLogger<RecommendationService>.Instance);
        using var scheduler = new RecomputeScheduler(service, store, null!, NullLogger<RecomputeScheduler>.Instance);

        scheduler.EnsureComputed(user.Id);
        await WaitUntil(() => users.FailuresLeft == 0);
        await Task.Delay(200);
        scheduler.EnsureComputed(user.Id);
        await WaitUntil(() => service.Get(user.Id) is not null);

        Assert.NotNull(service.Get(user.Id));
    }

    // docs/REVIEW.md PERF-6: the scheduled task fails when every user failed.
    [Fact]
    public async Task ComputeAll_FailsWhenEveryUserFails()
    {
        var users = new Users([NewUser("a"), NewUser("b")]) { FailuresLeft = 2 };
        var store = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, TimeProvider.System);
        var service = new RecommendationService(users, store, new LibrarySnapshotBuilder(new ListLibrary([]), new NullUserData()), new ProfileItemCache(System.IO.Path.Combine(_dir.Path, "profile-items.json"), NullLogger<ProfileItemCache>.Instance), new FixedConfig(), TimeProvider.System, NullLogger<RecommendationService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ComputeAllAsync(null, CancellationToken.None));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(50);
        }
    }

    private static User NewUser(string name) => new(name, "Jellyfin.Server.Implementations.Users.DefaultAuthenticationProvider", "Jellyfin.Server.Implementations.Users.DefaultPasswordResetProvider");

    private sealed class Users(List<User> list) : IUserGateway
    {
        public List<User> List { get; } = list;

        public int FailuresLeft { get; set; }

        public User? GetUser(Guid id)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new InvalidOperationException("transient");
            }

            return List.FirstOrDefault(u => u.Id == id);
        }

        public IReadOnlyList<User> GetUsers() => List.ToList();

        public bool IsAdministrator(User user) => false;
    }

    private sealed class ListLibrary(IReadOnlyList<BaseItem> all) : ILibraryGateway
    {
        public BaseItem? GetItem(Guid id) => all.FirstOrDefault(i => i.Id == id);

        public IReadOnlyList<BaseItem> GetItems(User? user, IReadOnlyList<BaseItemKind> kinds, bool? isFavorite = null, bool? isPlayed = null, bool? isResumable = null, bool withUserData = true)
            => isFavorite is null && isPlayed is null && isResumable is null ? all.Where(i => kinds.Contains(i.GetBaseItemKind())).ToList() : [];

        public bool IsVisible(BaseItem item, User user) => true;

        public IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> GetPeople(IReadOnlyList<BaseItem> items) => new Dictionary<Guid, IReadOnlyList<PersonInfo>>();

        public IReadOnlyList<Guid> GetLibraryIds(BaseItem item) => [];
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
}
