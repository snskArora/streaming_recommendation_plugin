using System;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.RatingsRecs.Api;

/// <summary>
/// Body of <c>POST /RatingsRecs/Quiz/Answer</c>.
/// </summary>
public sealed record QuizAnswerRequest
{
    /// <summary>Gets the item.</summary>
    [JsonPropertyName("itemId")]
    public Guid ItemId { get; init; }

    /// <summary>Gets the answer: "-3", "-1", "1", "3" or "unseen".</summary>
    [JsonPropertyName("answer")]
    public string? Answer { get; init; }
}
