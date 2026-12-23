using System;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.RatingsRecs.Quiz;

/// <summary>
/// One answer of the current quiz run.
/// </summary>
public sealed record QuizAnswer
{
    /// <summary>Gets the item.</summary>
    [JsonPropertyName("itemId")]
    public Guid ItemId { get; init; }

    /// <summary>Gets the answer: a level (-3, -1, 1, 3) or <see cref="QuizStatuses.Unseen"/>.</summary>
    [JsonPropertyName("answer")]
    public string Answer { get; init; } = QuizStatuses.Unseen;

    /// <summary>Gets the main genre of the item when it was answered.</summary>
    [JsonPropertyName("genre")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Genre { get; init; }

    /// <summary>Gets a value indicating whether the answer is a rating.</summary>
    [JsonIgnore]
    public bool IsRating => !string.Equals(Answer, QuizStatuses.Unseen, StringComparison.Ordinal);
}
