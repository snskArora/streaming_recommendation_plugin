using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Libraries;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using Jellyfin.Plugin.RatingsRecs.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RatingsRecs;

/// <summary>
/// Listens to <c>IUserDataManager.UserDataSaved</c> to catch Favourites set by other clients.
/// Events caused by the plugin's own writes are ignored through <see cref="SelfWriteGuard"/>.
/// Watched/abandoned signals are derived from user data when recommendations are computed.
/// </summary>
public sealed class UserDataListener : IHostedService
{
    private readonly IUserDataManager _userDataManager;
    private readonly IRatingStore _store;
    private readonly SelfWriteGuard _guard;
    private readonly IPluginConfigProvider _config;
    private readonly RecomputeScheduler _scheduler;
    private readonly LibraryScope _scope;
    private readonly ILogger<UserDataListener> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserDataListener"/> class.
    /// </summary>
    /// <param name="userDataManager">The user data manager.</param>
    /// <param name="store">The rating store.</param>
    /// <param name="guard">The self-write guard.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="scheduler">The recompute scheduler.</param>
    /// <param name="scope">The library scope.</param>
    /// <param name="logger">The logger.</param>
    public UserDataListener(IUserDataManager userDataManager, IRatingStore store, SelfWriteGuard guard, IPluginConfigProvider config, RecomputeScheduler scheduler, LibraryScope scope, ILogger<UserDataListener> logger)
    {
        _userDataManager = userDataManager;
        _store = store;
        _guard = guard;
        _config = config;
        _scheduler = scheduler;
        _scope = scope;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _userDataManager.UserDataSaved += OnUserDataSaved;
        _logger.LogInformation("Ratings & Recommendations: listening to user data changes");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _userDataManager.UserDataSaved -= OnUserDataSaved;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Determines whether a playback stop or a "mark as watched" changes "Watched, to rate" or the implicit signals:
    /// only movies and TV, and a stop only when the item ends up watched ("abandoned" needs 30+ days: the periodic
    /// task sees it). Music, audiobooks and stops halfway would otherwise recompute the user after every track.
    /// </summary>
    /// <param name="reason">The save reason.</param>
    /// <param name="item">The item.</param>
    /// <param name="data">The saved user data.</param>
    /// <returns><c>true</c> when the user should be recomputed.</returns>
    public static bool ChangesWatchSignals(UserDataSaveReason reason, BaseItem item, UserItemData data)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(data);
        var video = item.GetBaseItemKind() is BaseItemKind.Movie or BaseItemKind.Episode or BaseItemKind.Series or BaseItemKind.Season;
        return video && (reason == UserDataSaveReason.TogglePlayed || data.Played);
    }

    /// <summary>
    /// Determines whether a save can carry a favourite change from a client: the heart and rating endpoints
    /// (<c>UpdateUserRating</c>) and the generic <c>POST /UserItems/{id}/UserData</c> (<c>UpdateUserData</c>,
    /// docs/REVIEW.md UDS-4). The event does not say which field changed, so <see cref="ImplicitFavoriteRule"/> stays idempotent.
    /// </summary>
    /// <param name="reason">The save reason.</param>
    /// <returns><c>true</c> for the reasons that may change <c>IsFavorite</c>.</returns>
    public static bool CarriesFavourite(UserDataSaveReason reason)
        => reason is UserDataSaveReason.UpdateUserRating or UserDataSaveReason.UpdateUserData;

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        try
        {
            if (e?.Item is null || e.UserData is null || !_config.Current.Enabled)
            {
                return;
            }

            if (e.SaveReason is UserDataSaveReason.PlaybackFinished or UserDataSaveReason.TogglePlayed)
            {
                if (ChangesWatchSignals(e.SaveReason, e.Item, e.UserData))
                {
                    _scheduler.ScheduleUser(e.UserId, RecomputeScheduler.RatingDebounce);
                }

                return;
            }

            if (!CarriesFavourite(e.SaveReason))
            {
                return;
            }

            if (_guard.IsActive(e.UserId, e.Item.Id))
            {
                return;
            }

            var itemType = RateableItems.GetItemType(e.Item);
            if (itemType is null || !_scope.Includes(e.Item))
            {
                return;
            }

            if (ImplicitFavoriteRule.Apply(_store, e.UserId, e.Item.Id, itemType, e.UserData.IsFavorite, _config.Current.FavoriteFromOtherClientsCounts))
            {
                _logger.LogDebug("Implicit favourite rating updated for user {UserId}, item {ItemId}", e.UserId, e.Item.Id);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Failed to process a user data change");
        }
    }
}
