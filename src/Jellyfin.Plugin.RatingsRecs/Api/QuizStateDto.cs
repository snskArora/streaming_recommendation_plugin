using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.RatingsRecs.Api;

/// <summary>
/// The taste quiz of a user as the web client sees it.
/// </summary>
public sealed record QuizStateDto
{
    /// <summary>Gets a value indicating whether the quiz can be taken (switched on, libraries chosen).</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }

    /// <summary>Gets the status.</summary>
    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;

    /// <summary>Gets the run number.</summary>
    [JsonPropertyName("run")]
    public int Run { get; init; }

    /// <summary>Gets the ratings given in this run.</summary>
    [JsonPropertyName("rated")]
    public int Rated { get; init; }

    /// <summary>Gets the titles answered in this run.</summary>
    [JsonPropertyName("shown")]
    public int Shown { get; init; }

    /// <summary>Gets the ratings after which the run ends.</summary>
    [JsonPropertyName("target")]
    public int Target { get; init; }

    /// <summary>Gets the titles after which the run ends.</summary>
    [JsonPropertyName("maxCards")]
    public int MaxCards { get; init; }

    /// <summary>Gets a value indicating whether "Keep going" can still be chosen.</summary>
    [JsonPropertyName("canExtend")]
    public bool CanExtend { get; init; }

    /// <summary>Gets a value indicating whether the quiz should open by itself now.</summary>
    [JsonPropertyName("prompt")]
    public bool Prompt { get; init; }

    /// <summary>Gets a value indicating whether the run reached its end.</summary>
    [JsonPropertyName("ended")]
    public bool Ended { get; init; }

    /// <summary>Gets a value indicating whether the user reached the target at least once.</summary>
    [JsonPropertyName("completed")]
    public bool Completed { get; init; }

    /// <summary>Gets a value indicating whether the recommendations computed after the quiz are ready.</summary>
    [JsonPropertyName("ready")]
    public bool Ready { get; init; }

    /// <summary>Gets a value indicating whether there is an answer to undo.</summary>
    [JsonPropertyName("canUndo")]
    public bool CanUndo { get; init; }

    /// <summary>Gets the next titles (only from the calls that return titles).</summary>
    [JsonPropertyName("cards")]
    public IReadOnlyList<QuizCardDto> Cards { get; init; } = [];
}
