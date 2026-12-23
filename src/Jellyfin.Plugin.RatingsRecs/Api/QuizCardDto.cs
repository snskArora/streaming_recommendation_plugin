using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.RatingsRecs.Api;

/// <summary>
/// A title shown by the taste quiz.
/// </summary>
public sealed record QuizCardDto
{
    /// <summary>Gets the item id.</summary>
    [JsonPropertyName("itemId")]
    public Guid ItemId { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets the production year.</summary>
    [JsonPropertyName("year")]
    public int? Year { get; init; }

    /// <summary>Gets the type: "Movie" or "Series".</summary>
    [JsonPropertyName("type")]
    public string Type { get; init; } = "Movie";

    /// <summary>Gets the first two genres.</summary>
    [JsonPropertyName("genres")]
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>Gets the start of the overview.</summary>
    [JsonPropertyName("overview")]
    public string Overview { get; init; } = string.Empty;
}
