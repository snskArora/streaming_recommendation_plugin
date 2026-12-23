using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RatingsRecs.Recommendations;

/// <summary>
/// Triggers background recomputation: 30 s after the last rating change of a user (debounce),
/// after a library scan, shortly after start-up, and on demand when a user has no cache yet.
/// </summary>
public sealed class RecomputeScheduler : IHostedService, IDisposable
{
    /// <summary>
    /// Debounce after a rating change (docs/DESIGN.md: 30 seconds).
    /// </summary>
    public static readonly TimeSpan RatingDebounce = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LibraryScanDebounce = TimeSpan.FromSeconds(30);

    // Settings that only change how results are shown or delivered: saving them never needs a recomputation. Every other
    // setting, including ones added later, recomputes everybody (docs/REVIEW.md PERF-3).
    private static readonly HashSet<string> PresentationOnly = new(StringComparer.Ordinal)
    {
        nameof(PluginConfiguration.NameHate),
        nameof(PluginConfiguration.NameWatchable),
        nameof(PluginConfiguration.NameGood),
        nameof(PluginConfiguration.NameAmazing),
        nameof(PluginConfiguration.AmazingSetsFavorite),
        nameof(PluginConfiguration.HomeRowsMode),
        nameof(PluginConfiguration.HomeRowSize),
        nameof(PluginConfiguration.ShowSimilarRow),
        nameof(PluginConfiguration.SimilarRowSize),
        nameof(PluginConfiguration.ShowMenuEntry),
        nameof(PluginConfiguration.ReorderHomeSections),
        nameof(PluginConfiguration.QuizEnabled),
        nameof(PluginConfiguration.QuizTargetRatings),
        nameof(PluginConfiguration.QuizMaxCards),
        nameof(PluginConfiguration.QuizMaxCardsExtended),
        nameof(PluginConfiguration.QuizReminderDays),
        nameof(PluginConfiguration.QuizSeriesShare),
        nameof(PluginConfiguration.QuizPicksCollection),
        nameof(PluginConfiguration.QuizWeightRating),
        nameof(PluginConfiguration.QuizWeightPlayed),
        nameof(PluginConfiguration.QuizWeightRecency),
        nameof(PluginConfiguration.OverrideSuggestions),
        nameof(PluginConfiguration.SimilarProviderLibraryIds),
    };

    private readonly ConcurrentDictionary<Guid, Timer> _userTimers = new();
    private readonly ConcurrentDictionary<Guid, byte> _pending = new();
    private readonly ConcurrentDictionary<Task, byte> _running = new();
    private readonly RecommendationService _service;
    private readonly IRatingStore _store;
    private readonly ITaskManager _taskManager;
    private readonly ILogger<RecomputeScheduler> _logger;
    private readonly CancellationTokenSource _stopping = new();
    private Timer? _allTimer;
    private string? _computedWith;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecomputeScheduler"/> class.
    /// </summary>
    /// <param name="service">The recommendation service.</param>
    /// <param name="store">The rating store.</param>
    /// <param name="taskManager">The task manager.</param>
    /// <param name="logger">The logger.</param>
    public RecomputeScheduler(RecommendationService service, IRatingStore store, ITaskManager taskManager, ILogger<RecomputeScheduler> logger)
    {
        _service = service;
        _store = store;
        _taskManager = taskManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _store.RatingsChanged += OnRatingsChanged;
        _taskManager.TaskCompleted += OnTaskCompleted;
        if (Plugin.Instance is { } plugin)
        {
            // Settings saved by the administrator (weights, series mode...): recompute everybody shortly after.
            _computedWith = Fingerprint(plugin.Configuration);
            plugin.ConfigurationChanged += OnConfigurationChanged;
        }

        ScheduleAll(StartupDelay);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _store.RatingsChanged -= OnRatingsChanged;
        _taskManager.TaskCompleted -= OnTaskCompleted;
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);

        // Let a computation in progress stop before the services it uses are disposed (docs/REVIEW.md PERF-6).
        await Task.WhenAny(Task.WhenAll(_running.Keys), Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None)).ConfigureAwait(false);
    }

    /// <summary>
    /// Schedules a recomputation of one user.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="delay">The delay; a new request within the delay restarts it.</param>
    public void ScheduleUser(Guid userId, TimeSpan delay)
    {
        _pending[userId] = 0;
        var timer = _userTimers.GetOrAdd(userId, id => new Timer(_ => Run(() => ComputeUserAsync(id)), null, Timeout.Infinite, Timeout.Infinite));
        timer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Requests a computation for a user without cache, unless one is already pending.
    /// </summary>
    /// <param name="userId">The user.</param>
    public void EnsureComputed(Guid userId)
    {
        if (_service.Get(userId) is null && !_pending.ContainsKey(userId))
        {
            ScheduleUser(userId, TimeSpan.Zero);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var timer in _userTimers.Values)
        {
            timer.Dispose();
        }

        _allTimer?.Dispose();
        _stopping.Dispose();
    }

    /// <summary>
    /// Gets whether going from one configuration to another changes the recommendations.
    /// </summary>
    /// <param name="before">The configuration before saving.</param>
    /// <param name="after">The configuration after saving.</param>
    /// <returns><c>true</c> when a setting other than a presentation one changed.</returns>
    internal static bool AffectsRecommendations(PluginConfiguration before, PluginConfiguration after)
        => !string.Equals(Fingerprint(before), Fingerprint(after), StringComparison.Ordinal);

    private static string Fingerprint(PluginConfiguration configuration)
    {
        var node = JsonSerializer.SerializeToNode(configuration)!.AsObject();
        foreach (var name in PresentationOnly)
        {
            node.Remove(name);
        }

        return node.ToJsonString();
    }

    private async Task ComputeUserAsync(Guid userId)
    {
        // Cleared before the run: a failure lets the next EnsureComputed try again (docs/REVIEW.md UDS-8).
        _pending.TryRemove(userId, out _);
        await _service.ComputeAsync(userId, _stopping.Token).ConfigureAwait(false);
    }

    private void ScheduleAll(TimeSpan delay)
    {
        _allTimer ??= new Timer(_ => Run(() => _service.ComputeAllAsync(null, _stopping.Token)), null, Timeout.Infinite, Timeout.Infinite);
        _allTimer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void OnRatingsChanged(object? sender, RatingsChangedEventArgs e) => ScheduleUser(e.UserId, RatingDebounce);

    private void OnConfigurationChanged(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e)
    {
        if (e is not PluginConfiguration configuration)
        {
            return;
        }

        var fingerprint = Fingerprint(configuration);
        if (!string.Equals(Interlocked.Exchange(ref _computedWith, fingerprint), fingerprint, StringComparison.Ordinal))
        {
            ScheduleAll(TimeSpan.FromSeconds(10));
        }
    }

    private void OnTaskCompleted(object? sender, TaskCompletionEventArgs e)
    {
        if (string.Equals(e.Task?.ScheduledTask?.Key, "RefreshLibrary", StringComparison.Ordinal))
        {
            ScheduleAll(LibraryScanDebounce);
        }
    }

    private void Run(Func<Task> work)
    {
        var task = Task.Run(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Server stopping.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(ex, "Background recomputation failed");
            }
        });
        _running[task] = 0;
        task.ContinueWith(t => _running.TryRemove(t, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
