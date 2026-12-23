using System;
using System.Reflection;
using System.Threading;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using Jellyfin.Plugin.RatingsRecs.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using RatingsRecs.Plugin.Tests.Support;
using Xunit;

namespace RatingsRecs.Plugin.Tests;

// docs/REVIEW.md QUAL-10: the whole loop mirror -> SaveUserData -> UserDataSaved -> listener, with the event raised inside
// the save on the saving thread, as Jellyfin does.
public sealed class ListenerLoopTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly User _user = new("viewer", "Jellyfin.Server.Implementations.Users.DefaultAuthenticationProvider", "Jellyfin.Server.Implementations.Users.DefaultPasswordResetProvider");
    private readonly Movie _movie = new() { Id = Guid.NewGuid(), Name = "Film" };
    private readonly FixedConfig _config = new();
    private readonly RatingStore _store;
    private readonly EventRaisingUserData _userData;
    private readonly NativeMirror _mirror;
    private readonly UserDataListener _listener;

    public ListenerLoopTests()
    {
        _store = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, TimeProvider.System);
        var guard = new SelfWriteGuard();
        var manager = UserDataEvents.Create();
        _userData = new EventRaisingUserData((UserDataEvents)(object)manager);
        _mirror = new NativeMirror(_userData, guard, _config, NullLogger<NativeMirror>.Instance);
        var scheduler = new RecomputeScheduler(null!, _store, null!, NullLogger<RecomputeScheduler>.Instance);
        _listener = new UserDataListener(manager, _store, guard, _config, scheduler, new Jellyfin.Plugin.RatingsRecs.Libraries.LibraryScope(null!, _config), NullLogger<UserDataListener>.Instance);
        _listener.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _listener.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        _dir.Dispose();
    }

    [Fact]
    public void OwnMirrorWrite_DoesNotBecomeAnImplicitRating()
    {
        Assert.True(_mirror.Apply(_user, _movie, RatingLevels.Amazing));

        Assert.True(_userData.Data.IsFavorite);
        Assert.Null(_store.Get(_user.Id, _movie.Id));
    }

    [Fact]
    public void HeartFromAnotherClient_BecomesAnImplicitRating()
    {
        _userData.Data.IsFavorite = true;
        _userData.Save(_user, _movie, _userData.Data, UserDataSaveReason.UpdateUserRating);

        Assert.False(_store.Get(_user.Id, _movie.Id)!.IsExplicit);
    }

    [Fact]
    public void HeartFromAnotherClient_WhileTheMirrorWritesOnAnotherThread_IsNotLost()
    {
        // docs/REVIEW.md UDS-7: the guard only hides events raised on the thread that writes.
        _userData.DuringSave = () =>
        {
            var other = new Thread(() =>
            {
                var data = new UserItemData { Key = "other", IsFavorite = true };
                _userData.Raise(_user, _movie, data, UserDataSaveReason.UpdateUserRating);
            });
            other.Start();
            other.Join();
        };

        _mirror.Apply(_user, _movie, RatingLevels.Good);

        Assert.NotNull(_store.Get(_user.Id, _movie.Id));
    }

    [Fact]
    public void SwitchedOff_IgnoresHeartsFromOtherClients()
    {
        _config.Current.Enabled = false;
        _userData.Data.IsFavorite = true;
        _userData.Save(_user, _movie, _userData.Data, UserDataSaveReason.UpdateUserRating);

        Assert.Null(_store.Get(_user.Id, _movie.Id));
    }

    private sealed class FixedConfig : IPluginConfigProvider
    {
        public PluginConfiguration Current { get; } = new() { AmazingSetsFavorite = true };
    }

    // Jellyfin raises UserDataSaved inside SaveUserData, on the saving thread.
    private sealed class EventRaisingUserData(UserDataEvents events) : IUserDataGateway
    {
        public UserItemData Data { get; } = new() { Key = "k" };

        public Action? DuringSave { get; set; }

        public UserItemData? Get(User user, BaseItem item) => Data;

        public void Save(User user, BaseItem item, UserItemData data, UserDataSaveReason reason)
        {
            DuringSave?.Invoke();
            Raise(user, item, data, reason);
        }

        public void Raise(User user, BaseItem item, UserItemData data, UserDataSaveReason reason)
            => events.Handler?.Invoke(events, new UserDataSaveEventArgs { UserId = user.Id, Item = item, UserData = data, SaveReason = reason });
    }

    // IUserDataManager differs between 10.11 and 12: a proxy keeps only the UserDataSaved subscription.
#pragma warning disable CA1852 // DispatchProxy derives from it at run time.
    internal class UserDataEvents : DispatchProxy
#pragma warning restore CA1852
    {
        public EventHandler<UserDataSaveEventArgs>? Handler { get; private set; }

        public static IUserDataManager Create() => DispatchProxy.Create<IUserDataManager, UserDataEvents>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "add_UserDataSaved":
                    Handler += (EventHandler<UserDataSaveEventArgs>)args![0]!;
                    return null;
                case "remove_UserDataSaved":
                    Handler -= (EventHandler<UserDataSaveEventArgs>)args![0]!;
                    return null;
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }
}
