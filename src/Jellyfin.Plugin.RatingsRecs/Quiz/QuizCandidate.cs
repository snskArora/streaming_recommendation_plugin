using System;

namespace Jellyfin.Plugin.RatingsRecs.Quiz;

/// <summary>
/// A title the quiz may ask about.
/// </summary>
public sealed record QuizCandidate
{
    /// <summary>Gets the item id.</summary>
    public Guid Id { get; init; }

    /// <summary>Gets a value indicating whether the item is a series.</summary>
    public bool IsSeries { get; init; }

    /// <summary>Gets the first genre.</summary>
    public string? MainGenre { get; init; }

    /// <summary>Gets the production year.</summary>
    public int? Year { get; init; }

    /// <summary>Gets the community rating (0-10).</summary>
    public double? CommunityRating { get; init; }

    /// <summary>Gets the share of the other users who played the item (0-1).</summary>
    public double PlayedShare { get; init; }

    /// <summary>Gets the position among the titles the user finished without rating (0 = newest), or <c>null</c>.</summary>
    public int? FinishedRank { get; init; }

    /// <summary>Gets a value indicating whether the item is in the "Quiz picks" collection.</summary>
    public bool InPicks { get; init; }
}
