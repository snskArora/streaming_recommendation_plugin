using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.RatingsRecs.Quiz;

/// <summary>
/// A user's taste quiz, saved with the preferences so that a reload resumes on the same title.
/// </summary>
public sealed record QuizState
{
    /// <summary>Gets the status (<see cref="QuizStatuses"/>).</summary>
    [JsonPropertyName("status")]
    public string Status { get; init; } = QuizStatuses.New;

    /// <summary>Gets the run number: 1 for the first quiz, one more for every retake.</summary>
    [JsonPropertyName("run")]
    public int Run { get; init; } = 1;

    /// <summary>Gets how many times the user chose "Maybe later".</summary>
    [JsonPropertyName("skipCount")]
    public int SkipCount { get; init; }

    /// <summary>Gets when the quiz was last opened or postponed.</summary>
    [JsonPropertyName("lastPromptUtc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LastPromptUtc { get; init; }

    /// <summary>Gets a value indicating whether the user chose "Keep going".</summary>
    [JsonPropertyName("extended")]
    public bool Extended { get; init; }

    /// <summary>Gets a value indicating whether the user ever reached the target or chose "Done": no more prompts.</summary>
    [JsonPropertyName("completed")]
    public bool Completed { get; init; }

    /// <summary>Gets when the recommendations were last asked to be recomputed for the quiz.</summary>
    [JsonPropertyName("finishedUtc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? FinishedUtc { get; init; }

    /// <summary>Gets the answers of this run, oldest first.</summary>
    [JsonPropertyName("answers")]
    public IReadOnlyList<QuizAnswer> Answers { get; init; } = [];

    /// <summary>Gets the titles already picked and not answered yet, next first.</summary>
    [JsonPropertyName("pending")]
    public IReadOnlyList<Guid> Pending { get; init; } = [];
}
