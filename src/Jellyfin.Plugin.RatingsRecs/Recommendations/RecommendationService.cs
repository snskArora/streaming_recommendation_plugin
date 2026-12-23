using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Libraries;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging;
using RatingsRecs.Engine;

namespace Jellyfin.Plugin.RatingsRecs.Recommendations;

/// <summary>
/// Computes recommendations in the background and keeps them in an in-memory cache per user.
/// HTTP requests only read the cache (docs/DESIGN.md sections 6.4 and 8).
/// </summary>
public sealed class RecommendationService : IDisposable
{
    private readonly ConcurrentDictionary<Guid, UserRecommendations> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IUserGateway _users;
    private readonly IRatingStore _store;
    private readonly LibrarySnapshotBuilder _snapshots;
    private readonly ProfileItemCache _profileItems;
    private readonly IPluginConfigProvider _config;
    private readonly TimeProvider _clock;
    private readonly ILogger<RecommendationService> _logger;
    private int _computingAll;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecommendationService"/> class.
    /// </summary>
    /// <param name="users">The user gateway.</param>
    /// <param name="store">The rating store.</param>
    /// <param name="snapshots">The library snapshot builder.</param>
    /// <param name="profileItems">The features of rated items, kept after they leave the library.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">The logger.</param>
    public RecommendationService(IUserGateway users, IRatingStore store, LibrarySnapshotBuilder snapshots, ProfileItemCache profileItems, IPluginConfigProvider config, TimeProvider clock, ILogger<RecommendationService> logger)
    {
        _users = users;
        _store = store;
        _snapshots = snapshots;
        _profileItems = profileItems;
        _config = config;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Gets the latest season credits report (computed with every full recomputation).
    /// </summary>
    public SeasonCreditsReport? CreditsReport { get; private set; }

    /// <summary>
    /// Gets the cached recommendations of a user, or <c>null</c> if not computed yet.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>The recommendations.</returns>
    public UserRecommendations? Get(Guid userId) => _cache.GetValueOrDefault(userId);

    /// <summary>
    /// Recomputes the recommendations of one user.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public Task ComputeAsync(Guid userId, CancellationToken cancellationToken) => ComputeAsync(userId, null, cancellationToken);

    /// <summary>
    /// Recomputes the recommendations of every user.
    /// </summary>
    /// <param name="progress">Progress (0-100).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task ComputeAllAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        // The 6-hour task and the internal timer (start-up, scan, settings) may coincide: one full pass is enough.
        if (Interlocked.Exchange(ref _computingAll, 1) == 1)
        {
            _logger.LogInformation("A recomputation of every user is already running; this one is skipped");
            return;
        }

        try
        {
            // Read once for the whole pass: the credits report and every user in whole-series mode (docs/REVIEW.md PERF-2).
            IReadOnlyList<Episode>? episodes = null;
            try
            {
                episodes = _snapshots.AllEpisodes();
                CreditsReport = _snapshots.CreditsReport(episodes);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Could not compute the season credits report");
            }

            progress?.Report(5);
            var users = _users.GetUsers();
            var failures = 0;
            for (var i = 0; i < users.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await ComputeAsync(users[i].Id, episodes, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    failures++;
                    _logger.LogError(ex, "Recommendations failed for user {UserId}", users[i].Id);
                }

                progress?.Report(5 + (95.0 * (i + 1) / users.Count));
            }

            // Deleted users: their cached library context would otherwise stay in memory until restart.
            var existing = users.Select(u => u.Id).ToHashSet();
            foreach (var id in _cache.Keys.Where(id => !existing.Contains(id)).ToList())
            {
                _cache.TryRemove(id, out _);
            }

            _profileItems.Keep(users.SelectMany(u => _store.GetAll(u.Id)).Select(r => r.ItemId).ToHashSet());
            _profileItems.Save();
            _logger.LogInformation("Recommendations recomputed for {Users} users", users.Count);

            // The scheduled task shows "Failed" instead of "Completed" when nobody could be computed (docs/REVIEW.md PERF-6).
            if (users.Count > 0 && failures == users.Count)
            {
                throw new InvalidOperationException("Recommendations failed for every user; see the errors above in the log.");
            }
        }
        finally
        {
            Volatile.Write(ref _computingAll, 0);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    private async Task ComputeAsync(Guid userId, IReadOnlyList<Episode>? libraryEpisodes, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var user = _users.GetUser(userId);
            if (user is null)
            {
                _cache.TryRemove(userId, out _);
                return;
            }

            ComputeCore(user, libraryEpisodes, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ComputeCore(Jellyfin.Database.Implementations.Entities.User user, IReadOnlyList<Episode>? libraryEpisodes, CancellationToken cancellationToken)
    {
        var total = Stopwatch.StartNew();
        var config = _config.Current;
        var now = _clock.GetUtcNow().UtcDateTime;
        var mode = SeriesModes.Effective(config, _store.GetPreferences(user.Id));
        var settings = EngineSettingsFactory.From(config);
        var snapshot = LibraryScope.HasSelection(config)
            ? _snapshots.Build(user, SeriesModes.SeasonsRateable(mode), settings, libraryEpisodes)
            : new LibrarySnapshot([], new Dictionary<Guid, string>(), []);
        cancellationToken.ThrowIfCancellationRequested();
        var stored = _store.GetAll(user.Id);
        var signals = SignalBuilder.Build(stored, snapshot.Facts, config, now);
        var rated = stored.Select(r => r.ItemId).ToHashSet();

        // Ratings of items the user no longer sees keep their weight in the profile (docs/DESIGN.md 6.4).
        var visible = snapshot.Items.Select(i => i.Id).ToHashSet();
        _profileItems.Remember(snapshot.Items.Where(i => rated.Contains(i.Id)));
        var profileOnly = _profileItems.Get(rated.Where(id => !visible.Contains(id)));
        _profileItems.Save();
        var request = new RecommendationRequest
        {
            Library = snapshot.Items,
            ProfileOnly = profileOnly,
            Ratings = signals,
            UserKey = user.Id.ToString("N", CultureInfo.InvariantCulture),
            NowUtc = now,
            Settings = settings,
            Mode = mode,
        };

        var engine = Stopwatch.StartNew();
        var result = RecommendationEngine.Recommend(request);
        var rateThese = RateTheseList.Build(snapshot.Facts, snapshot.Items, mode, rated);
        var context = EngineContext.Create(request);
        engine.Stop();
        total.Stop();

        _cache[user.Id] = new UserRecommendations
        {
            ComputedUtc = now,
            Ranked = result.Items,
            Kinds = snapshot.Kinds,
            RateThese = rateThese,
            ExplicitRatingCount = result.ExplicitRatingCount,
            IsColdStart = result.IsColdStart,
            EngineDuration = engine.Elapsed,
            TotalDuration = total.Elapsed,
            Context = context,
        };

        // The user id, at Debug: user names do not belong in logs that people paste in public issues (docs/REVIEW.md QUAL-6).
        _logger.LogDebug(
            "Recommendations for user {UserId}: {Count} candidates from {Library} items and {Signals} signals, engine {EngineMs} ms, total {TotalMs} ms",
            user.Id,
            result.Items.Count,
            snapshot.Items.Count,
            signals.Count,
            (long)engine.Elapsed.TotalMilliseconds,
            (long)total.Elapsed.TotalMilliseconds);
    }
}
