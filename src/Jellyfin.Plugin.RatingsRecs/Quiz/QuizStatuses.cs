namespace Jellyfin.Plugin.RatingsRecs.Quiz;

/// <summary>
/// The states of a user's taste quiz: new, open, done; open and "Maybe later" give skipped, which reopens once after
/// the reminder delay; a second "Maybe later" gives dismissed. A retake reopens from any state.
/// </summary>
public static class QuizStatuses
{
    /// <summary>Never prompted.</summary>
    public const string New = "new";

    /// <summary>In progress.</summary>
    public const string Open = "open";

    /// <summary>Postponed once: one reminder follows.</summary>
    public const string Skipped = "skipped";

    /// <summary>Postponed twice: no more prompts.</summary>
    public const string Dismissed = "dismissed";

    /// <summary>Finished.</summary>
    public const string Done = "done";

    /// <summary>The answer "Haven't seen it".</summary>
    public const string Unseen = "unseen";
}
