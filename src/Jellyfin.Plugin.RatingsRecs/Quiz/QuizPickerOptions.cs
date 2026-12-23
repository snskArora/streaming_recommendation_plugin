namespace Jellyfin.Plugin.RatingsRecs.Quiz;

/// <summary>
/// Settings of <see cref="QuizPicker"/>.
/// </summary>
public sealed record QuizPickerOptions
{
    /// <summary>Gets the weight of the community rating.</summary>
    public double WeightRating { get; init; } = 0.45;

    /// <summary>Gets the weight of the share of other users who played the title.</summary>
    public double WeightPlayed { get; init; } = 0.35;

    /// <summary>Gets the weight of recency.</summary>
    public double WeightRecency { get; init; } = 0.20;

    /// <summary>Gets the share of series in a batch.</summary>
    public double SeriesShare { get; init; } = 0.25;

    /// <summary>Gets the current year.</summary>
    public int CurrentYear { get; init; }

    /// <summary>Gets the seed: the same for a user and run, so the order is stable across reloads.</summary>
    public int Seed { get; init; }
}
