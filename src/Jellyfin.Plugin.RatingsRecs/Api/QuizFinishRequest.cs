using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.RatingsRecs.Api;

/// <summary>
/// Body of <c>POST /RatingsRecs/Quiz/Finish</c>.
/// </summary>
public sealed record QuizFinishRequest
{
    /// <summary>Gets the outcome: "done", "later" or "extend" (Keep going).</summary>
    [JsonPropertyName("outcome")]
    public string? Outcome { get; init; }
}
