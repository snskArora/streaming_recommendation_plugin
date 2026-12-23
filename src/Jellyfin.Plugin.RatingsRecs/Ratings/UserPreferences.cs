using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.RatingsRecs.Ratings;

/// <summary>
/// Per-user preferences, stored in the user's rating file.
/// </summary>
public sealed record UserPreferences
{
    /// <summary>
    /// Gets the user's own series rating mode ("Series", "Season", "Both"), or <c>null</c> to follow the server default.
    /// </summary>
    [JsonPropertyName("seriesMode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SeriesMode { get; init; }

    /// <summary>
    /// Gets the taste quiz of the user, or <c>null</c> if it was never opened.
    /// </summary>
    [JsonPropertyName("quiz")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Jellyfin.Plugin.RatingsRecs.Quiz.QuizState? Quiz { get; init; }
}
