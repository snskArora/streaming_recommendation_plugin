using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs.Api;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Libraries;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.RatingsRecs.Quiz;

/// <summary>
/// The taste quiz: state per user, the titles to ask (inputs for <see cref="QuizPicker"/>) and the answers.
/// Titles come only from the server's own library, through the library gateway, so library access, parental control
/// and the included libraries apply to the quiz and to the "other users played it" signal alike.
/// </summary>
public sealed class QuizService
{
    /// <summary>The largest batch a call returns.</summary>
    public const int MaxBatch = 12;

    private const int OverviewLength = 220;
    private const int PosterAttempts = 8;
    private static readonly TimeSpan PlayedCacheLifetime = TimeSpan.FromMinutes(10);

    private readonly ILibraryGateway _library;
    private readonly IUserGateway _users;
    private readonly IRatingStore _store;
    private readonly IPluginConfigProvider _config;
    private readonly TimeProvider _clock;
    private readonly Func<User, Guid, int, bool> _rate;
    private readonly Action<User, Guid> _unrate;
    private readonly Func<Guid, IReadOnlyList<Guid>> _finishedUnrated;
    private readonly Action<Guid> _recomputeNow;
    private readonly Func<Guid, DateTime?> _computedAt;
    private readonly ConcurrentDictionary<Guid, object> _gates = new();
    private readonly object _playedLock = new();
    private DateTime _playedAt = DateTime.MinValue;
    private Dictionary<Guid, HashSet<Guid>> _played = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="QuizService"/> class.
    /// </summary>
    /// <param name="library">The library gateway (limited to the included libraries).</param>
    /// <param name="users">The users.</param>
    /// <param name="store">The rating store, which also keeps the quiz state.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="rate">Rates a title for a user; <c>false</c> if refused.</param>
    /// <param name="unrate">Removes the rating of a title.</param>
    /// <param name="finishedUnrated">The titles a user finished without rating, newest first.</param>
    /// <param name="recomputeNow">Recomputes the recommendations of a user at once.</param>
    /// <param name="computedAt">When the recommendations of a user were last computed.</param>
    public QuizService(
        ILibraryGateway library,
        IUserGateway users,
        IRatingStore store,
        IPluginConfigProvider config,
        TimeProvider clock,
        Func<User, Guid, int, bool> rate,
        Action<User, Guid> unrate,
        Func<Guid, IReadOnlyList<Guid>> finishedUnrated,
        Action<Guid> recomputeNow,
        Func<Guid, DateTime?> computedAt)
    {
        _computedAt = computedAt;
        _library = library;
        _users = users;
        _store = store;
        _config = config;
        _clock = clock;
        _rate = rate;
        _unrate = unrate;
        _finishedUnrated = finishedUnrated;
        _recomputeNow = recomputeNow;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Gets the quiz of a user without changing it.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns>The state.</returns>
    public QuizStateDto State(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Describe(user.Id, Read(user.Id), []);
    }

    /// <summary>
    /// Opens the quiz if it is due and gets the next titles; the same titles are returned until they are answered.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="count">The number of titles wanted.</param>
    /// <returns>The state with the titles.</returns>
    public QuizStateDto Next(User user, int count)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (Gate(user.Id))
        {
            var config = _config.Current;
            var state = Read(user.Id);
            if (!Available(config))
            {
                return Describe(user.Id, state, []);
            }

            // A postponed quiz opens again only when its reminder is due: a request sent before "Maybe later" and
            // answered after it must not bring the quiz back.
            var changed = false;
            if ((state.Status is QuizStatuses.New or QuizStatuses.Skipped) && Due(state, config))
            {
                state = state with { Status = QuizStatuses.Open, LastPromptUtc = Now };
                changed = true;
            }

            if (!string.Equals(state.Status, QuizStatuses.Open, StringComparison.Ordinal) || Ended(state, config))
            {
                if (changed)
                {
                    Write(user.Id, state);
                }

                return Describe(user.Id, state, []);
            }

            var take = Math.Clamp(count, 1, MaxBatch);
            var pool = BuildPool(user, state, config);
            var pending = state.Pending.Where(id => pool.ContainsKey(id) && HasPoster(id)).ToList();
            if (pending.Count == 0)
            {
                var remaining = Limit(state, config) - state.Answers.Count;
                var options = new QuizPickerOptions
                {
                    WeightRating = config.QuizWeightRating,
                    WeightPlayed = config.QuizWeightPlayed,
                    WeightRecency = config.QuizWeightRecency,
                    SeriesShare = config.QuizSeriesShare,
                    CurrentYear = Now.Year,
                    Seed = BitConverter.ToInt32(user.Id.ToByteArray(), 0) ^ (state.Run * 397),
                };
                var want = Math.Min(take, remaining);
                var candidates = pool.Values.Select(p => p.Candidate).ToList();

                // The library list carries no image data: the poster is checked on the few titles picked, and a title
                // without one is replaced by the next pick.
                for (var attempt = 0; attempt < PosterAttempts && pending.Count < want && candidates.Count > 0; attempt++)
                {
                    var batch = QuizPicker.NextBatch(candidates, state.Answers, options, want - pending.Count);
                    if (batch.Count == 0)
                    {
                        break;
                    }

                    pending.AddRange(batch.Where(HasPoster));
                    candidates = candidates.Where(c => !batch.Contains(c.Id)).ToList();
                }
            }

            if (changed || !pending.SequenceEqual(state.Pending))
            {
                state = state with { Pending = pending };
                Write(user.Id, state);
            }

            var cards = pending.Take(take).Select(id => Card(_library.GetItem(id) ?? pool[id].Item)).ToList();
            var dto = Describe(user.Id, state, cards);

            // Nothing left to ask: the run is over even if the target was not reached.
            return cards.Count == 0 ? dto with { Ended = true } : dto;
        }
    }

    /// <summary>
    /// Records an answer; a level also rates the title.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="itemId">The title, one of those handed out by <see cref="Next"/>.</param>
    /// <param name="answer">"-3", "-1", "1", "3" or "unseen".</param>
    /// <returns>The new state, or <c>null</c> if the answer is refused.</returns>
    public QuizStateDto? Answer(User user, Guid itemId, string? answer)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (Gate(user.Id))
        {
            var state = Read(user.Id);
            if (!Available(_config.Current) || !string.Equals(state.Status, QuizStatuses.Open, StringComparison.Ordinal) || !state.Pending.Contains(itemId))
            {
                return null;
            }

            var text = (answer ?? string.Empty).Trim();
            var unseen = string.Equals(text, QuizStatuses.Unseen, StringComparison.OrdinalIgnoreCase);
            if (!unseen)
            {
                if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
                    || !RatingLevels.IsValid(value)
                    || !_rate(user, itemId, value))
                {
                    return null;
                }

                text = value.ToString(CultureInfo.InvariantCulture);
            }

            var entry = new QuizAnswer
            {
                ItemId = itemId,
                Answer = unseen ? QuizStatuses.Unseen : text,
                Genre = _library.GetItem(itemId)?.Genres?.FirstOrDefault(),
            };
            state = state with
            {
                Answers = state.Answers.Append(entry).ToList(),
                Pending = state.Pending.Where(id => id != itemId).ToList(),
            };

            // The target is reached: the quiz counts as taken from now on (no more prompts, whatever happens to the
            // dialog) and the recommendations are recomputed at once.
            var reached = !unseen && state.Answers.Count(a => a.IsRating) == Math.Max(1, _config.Current.QuizTargetRatings);
            if (reached)
            {
                state = state with { Completed = true, FinishedUtc = Now };
            }

            Write(user.Id, state);
            if (reached)
            {
                _recomputeNow(user.Id);
            }

            return Describe(user.Id, state, []);
        }
    }

    /// <summary>
    /// Takes back the last answer and its rating; the title is asked again.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns>The state with the titles, the undone one first.</returns>
    public QuizStateDto Undo(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (Gate(user.Id))
        {
            var state = Read(user.Id);
            if (state.Answers.Count == 0 || !string.Equals(state.Status, QuizStatuses.Open, StringComparison.Ordinal))
            {
                return Describe(user.Id, state, []);
            }

            var last = state.Answers[^1];

            if (last.IsRating)
            {
                _unrate(user, last.ItemId);
            }

            Write(user.Id, state with
            {
                Answers = state.Answers.Take(state.Answers.Count - 1).ToList(),
                Pending = new[] { last.ItemId }.Concat(state.Pending.Where(id => id != last.ItemId)).ToList(),
            });
            return Next(user, MaxBatch / 2);
        }
    }

    /// <summary>
    /// Ends, postpones or extends the run.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="outcome">"done", "later" (Maybe later) or "extend" (Keep going).</param>
    /// <returns>The new state, or <c>null</c> for an unknown outcome.</returns>
    public QuizStateDto? Finish(User user, string? outcome)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (Gate(user.Id))
        {
            var state = Read(user.Id);
            switch (outcome)
            {
                case "done":
                    state = state with { Status = QuizStatuses.Done, Pending = [], Completed = true, FinishedUtc = Now };
                    Write(user.Id, state);
                    _recomputeNow(user.Id);
                    break;
                case "later":
                    var skips = state.SkipCount + 1;
                    state = state with { Status = skips >= 2 ? QuizStatuses.Dismissed : QuizStatuses.Skipped, SkipCount = skips, LastPromptUtc = Now };
                    Write(user.Id, state);
                    break;
                case "extend":
                    state = state with { Extended = true };
                    Write(user.Id, state);
                    break;
                default:
                    return null;
            }

            return Describe(user.Id, state, []);
        }
    }

    /// <summary>
    /// Starts a new run (retake): only titles not rated yet are asked, earlier ratings stay.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns>The state with the first titles.</returns>
    public QuizStateDto Restart(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (Gate(user.Id))
        {
            var state = Read(user.Id);
            if (!Available(_config.Current))
            {
                return Describe(user.Id, state, []);
            }

            Write(user.Id, new QuizState { Status = QuizStatuses.Open, Run = state.Run + 1, LastPromptUtc = Now, Completed = state.Completed });
            return Next(user, MaxBatch / 2);
        }
    }

    private static bool Available(PluginConfiguration config) => config.Enabled && config.QuizEnabled && LibraryScope.HasSelection(config);

    private static int Limit(QuizState state, PluginConfiguration config)
    {
        var max = Math.Max(1, config.QuizMaxCards);
        return state.Extended ? Math.Max(max, config.QuizMaxCardsExtended) : max;
    }

    private static bool Ended(QuizState state, PluginConfiguration config)
        => state.Answers.Count >= Limit(state, config)
            || (!state.Extended && state.Answers.Count(a => a.IsRating) >= Math.Max(1, config.QuizTargetRatings));

    private static QuizCardDto Card(BaseItem item)
    {
        var overview = string.Join(' ', (item.Overview ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (overview.Length > OverviewLength)
        {
            overview = string.Concat(overview.AsSpan(0, OverviewLength).TrimEnd(), "…");
        }

        return new QuizCardDto
        {
            ItemId = item.Id,
            Name = item.Name ?? string.Empty,
            Year = item.ProductionYear,
            Type = item.GetBaseItemKind() == BaseItemKind.Series ? "Series" : "Movie",
            Genres = (item.Genres ?? []).Take(2).ToList(),
            Overview = overview,
        };
    }

    private QuizStateDto Describe(Guid userId, QuizState state, IReadOnlyList<QuizCardDto> cards)
    {
        var config = _config.Current;
        var available = Available(config);
        var open = string.Equals(state.Status, QuizStatuses.Open, StringComparison.Ordinal);
        var due = Due(state, config);
        return new QuizStateDto
        {
            Enabled = available,
            Status = state.Status,
            Run = state.Run,
            Rated = state.Answers.Count(a => a.IsRating),
            Shown = state.Answers.Count,
            Target = Math.Max(1, config.QuizTargetRatings),
            MaxCards = Limit(state, config),
            CanExtend = !state.Extended && state.Answers.Count < Math.Max(config.QuizMaxCards, config.QuizMaxCardsExtended),
            // Only the first quiz opens by itself; a retake left unfinished never does.
            Prompt = available && due && !state.Completed && state.Run <= 1,
            Completed = state.Completed,
            Ready = state.FinishedUtc is DateTime finished && _computedAt(userId) is DateTime computed && computed >= finished,
            Ended = open && Ended(state, config),
            CanUndo = open && state.Answers.Count > 0,
            Cards = cards,
        };
    }

    // New and open quizzes are due; a postponed one once, after the reminder delay.
    private bool Due(QuizState state, PluginConfiguration config) => state.Status switch
    {
        QuizStatuses.New or QuizStatuses.Open => true,
        QuizStatuses.Skipped => state.SkipCount <= 1 && (state.LastPromptUtc ?? DateTime.MinValue).AddDays(Math.Max(0, config.QuizReminderDays)) <= Now,
        _ => false,
    };

    private Dictionary<Guid, (QuizCandidate Candidate, BaseItem Item)> BuildPool(User user, QuizState state, PluginConfiguration config)
    {
        var rated = _store.GetAll(user.Id).Where(r => r.IsExplicit).Select(r => r.ItemId).ToHashSet();
        var answered = state.Answers.Select(a => a.ItemId).ToHashSet();
        var finished = _finishedUnrated(user.Id).Select((id, rank) => (id, rank)).GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.First().rank);
        var picks = PickIds(user, config.QuizPicksCollection);
        var others = PlayedByUser().Where(p => p.Key != user.Id).Select(p => p.Value).ToList();

        var pool = new Dictionary<Guid, (QuizCandidate Candidate, BaseItem Item)>();
        foreach (var item in _library.GetItems(user, RateableItems.Kinds, withUserData: false))
        {
            if (rated.Contains(item.Id) || answered.Contains(item.Id))
            {
                continue;
            }

            pool[item.Id] = (new QuizCandidate
            {
                Id = item.Id,
                IsSeries = item.GetBaseItemKind() == BaseItemKind.Series,
                MainGenre = item.Genres?.FirstOrDefault(),
                Year = item.ProductionYear,
                CommunityRating = item.CommunityRating,
                PlayedShare = others.Count == 0 ? 0 : (double)others.Count(set => set.Contains(item.Id)) / others.Count,
                FinishedRank = finished.TryGetValue(item.Id, out var rank) ? rank : null,
                InPicks = picks.Contains(item.Id),
            }, item);
        }

        return pool;
    }

    private bool HasPoster(Guid itemId) => _library.GetItem(itemId)?.HasImage(ImageType.Primary) == true;

    private HashSet<Guid> PickIds(User user, string? collectionName)
    {
        var ids = new HashSet<Guid>();
        if (string.IsNullOrWhiteSpace(collectionName))
        {
            return ids;
        }

        foreach (var boxSet in _library.GetItems(user, [BaseItemKind.BoxSet], withUserData: false).OfType<Folder>())
        {
            if (string.Equals(boxSet.Name?.Trim(), collectionName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                ids.UnionWith(boxSet.GetLinkedChildren().Select(child => child.Id));
            }
        }

        return ids;
    }

    // What every user played (movies, and series with at least one episode played), read at most every ten minutes.
    private Dictionary<Guid, HashSet<Guid>> PlayedByUser()
    {
        lock (_playedLock)
        {
            if (Now - _playedAt < PlayedCacheLifetime)
            {
                return _played;
            }

            var played = new Dictionary<Guid, HashSet<Guid>>();
            foreach (var other in _users.GetUsers())
            {
                var ids = _library.GetItems(other, [BaseItemKind.Movie], isPlayed: true, withUserData: false).Select(i => i.Id).ToHashSet();
                ids.UnionWith(_library.GetItems(other, [BaseItemKind.Episode], isPlayed: true, withUserData: false).OfType<Episode>().Select(e => e.SeriesId));
                played[other.Id] = ids;
            }

            _played = played;
            _playedAt = Now;
            return played;
        }
    }

    private QuizState Read(Guid userId) => _store.GetPreferences(userId).Quiz ?? new QuizState();

    private void Write(Guid userId, QuizState state) => _store.UpdatePreferences(userId, preferences => preferences with { Quiz = state });

    private object Gate(Guid userId) => _gates.GetOrAdd(userId, _ => new object());
}
