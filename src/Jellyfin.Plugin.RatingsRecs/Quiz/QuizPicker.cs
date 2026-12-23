using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.RatingsRecs.Quiz;

/// <summary>
/// Chooses the next quiz titles. Pure: no Jellyfin types, deterministic for a seed.
/// Order: finished but not rated (newest first), then the "Quiz picks" collection, then the rest by score.
/// A batch holds at most two titles per main genre and per decade and about one series in four.
/// </summary>
public static class QuizPicker
{
    /// <summary>Titles of one main genre or decade allowed in a batch.</summary>
    public const int MaxPerGroup = 2;

    /// <summary>"Haven't seen it" answers in a row after which only well-known titles are asked.</summary>
    public const int UnseenStreak = 3;

    /// <summary>Dislikes in one main genre after which the genre is left out of the run.</summary>
    public const int DislikesToDropGenre = 2;

    /// <summary>Share of the pool, by score, used after an unseen streak.</summary>
    public const double TopShare = 0.2;

    private const int RecencyYears = 30;

    /// <summary>
    /// Gets the score of a title: community rating, popularity among the other users, recency.
    /// </summary>
    /// <param name="candidate">The title.</param>
    /// <param name="options">The settings.</param>
    /// <returns>The score.</returns>
    public static double Score(QuizCandidate candidate, QuizPickerOptions options)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(options);
        var rating = Math.Clamp((candidate.CommunityRating ?? 0) / 10, 0, 1);
        var recency = candidate.Year is int year ? Math.Clamp(1 - ((double)(options.CurrentYear - year) / RecencyYears), 0, 1) : 0;
        return (options.WeightRating * rating) + (options.WeightPlayed * Math.Clamp(candidate.PlayedShare, 0, 1)) + (options.WeightRecency * recency);
    }

    /// <summary>
    /// Chooses the next batch.
    /// </summary>
    /// <param name="pool">The titles not rated and not answered in this run.</param>
    /// <param name="history">The answers of this run, oldest first.</param>
    /// <param name="options">The settings.</param>
    /// <param name="count">The batch size.</param>
    /// <returns>The chosen ids, in asking order.</returns>
    public static IReadOnlyList<Guid> NextBatch(IReadOnlyList<QuizCandidate> pool, IReadOnlyList<QuizAnswer> history, QuizPickerOptions options, int count)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(options);
        if (count <= 0 || pool.Count == 0)
        {
            return [];
        }

        var dropped = history
            .Where(a => a.Genre is not null && string.Equals(a.Answer, "-3", StringComparison.Ordinal))
            .GroupBy(a => a.Genre!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= DislikesToDropGenre)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = pool.Where(c => c.MainGenre is null || !dropped.Contains(c.MainGenre)).ToList();

        var streak = 0;
        for (var i = history.Count - 1; i >= 0 && !history[i].IsRating; i--)
        {
            streak++;
        }

        List<QuizCandidate> ordered;
        if (streak >= UnseenStreak)
        {
            var top = Math.Max(count, (int)Math.Ceiling(candidates.Count * TopShare));
            ordered = candidates.OrderByDescending(c => Score(c, options)).ThenBy(c => Jitter(c.Id, options.Seed)).Take(top).ToList();
        }
        else
        {
            ordered = candidates
                .OrderBy(Tier)
                .ThenBy(c => Tier(c) switch
                {
                    0 => c.FinishedRank ?? 0,
                    1 => Jitter(c.Id, options.Seed),
                    _ => -(Score(c, options) + (0.1 * Jitter(c.Id, options.Seed))),
                })
                .ThenBy(c => c.Id)
                .ToList();
        }

        return Select(ordered, options, count);
    }

    private static int Tier(QuizCandidate candidate) => candidate.FinishedRank is not null ? 0 : candidate.InPicks ? 1 : 2;

    private static List<Guid> Select(List<QuizCandidate> ordered, QuizPickerOptions options, int count)
    {
        var seriesAvailable = ordered.Count(c => c.IsSeries);
        var moviesAvailable = ordered.Count - seriesAvailable;
        var seriesTarget = Math.Min(seriesAvailable, (int)Math.Round(count * Math.Clamp(options.SeriesShare, 0, 1), MidpointRounding.AwayFromZero));
        var movieTarget = Math.Min(moviesAvailable, count - seriesTarget);
        seriesTarget = Math.Min(seriesAvailable, count - movieTarget);

        var picked = new SortedSet<int>();
        var genres = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var decades = new Dictionary<int, int>();
        var series = 0;
        var movies = 0;

        // First with every limit, then without the genre and decade limits if the batch is not full.
        foreach (var strict in new[] { true, false })
        {
            for (var i = 0; i < ordered.Count && picked.Count < count; i++)
            {
                var candidate = ordered[i];
                if (picked.Contains(i) || (candidate.IsSeries ? series >= seriesTarget : movies >= movieTarget))
                {
                    continue;
                }

                var decade = candidate.Year is int year ? year / 10 : -1;
                if (strict
                    && ((candidate.MainGenre is not null && genres.GetValueOrDefault(candidate.MainGenre) >= MaxPerGroup)
                        || (decade >= 0 && decades.GetValueOrDefault(decade) >= MaxPerGroup)))
                {
                    continue;
                }

                picked.Add(i);
                if (candidate.MainGenre is not null)
                {
                    genres[candidate.MainGenre] = genres.GetValueOrDefault(candidate.MainGenre) + 1;
                }

                if (decade >= 0)
                {
                    decades[decade] = decades.GetValueOrDefault(decade) + 1;
                }

                if (candidate.IsSeries)
                {
                    series++;
                }
                else
                {
                    movies++;
                }
            }
        }

        return picked.Select(i => ordered[i].Id).ToList();
    }

    // FNV-1a over the id and the seed: the same on every machine and run, unlike GetHashCode.
    private static double Jitter(Guid id, int seed)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var b in id.ToByteArray().Concat(BitConverter.GetBytes(seed)))
            {
                hash = (hash ^ b) * 16777619u;
            }

            return hash / (double)uint.MaxValue;
        }
    }
}
