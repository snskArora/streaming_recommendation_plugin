using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.RatingsRecs.Libraries;

/// <summary>
/// The libraries the plugin works in (<see cref="PluginConfiguration.IncludedLibraryIds"/>).
/// With no library selected nothing is recommended, and ratings are accepted everywhere.
/// </summary>
public sealed class LibraryScope
{
    private readonly ILibraryGateway _library;
    private readonly IPluginConfigProvider _config;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryScope"/> class.
    /// </summary>
    /// <param name="library">The unfiltered library gateway.</param>
    /// <param name="config">The configuration.</param>
    public LibraryScope(ILibraryGateway library, IPluginConfigProvider config)
    {
        _library = library;
        _config = config;
    }

    /// <summary>
    /// Gets a value indicating whether at least one library is selected.
    /// </summary>
    public bool Active => HasSelection(_config.Current);

    /// <summary>
    /// Tells whether at least one library is selected.
    /// </summary>
    /// <param name="config">The configuration.</param>
    /// <returns><c>true</c> when the list is not empty.</returns>
    public static bool HasSelection(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return (config.IncludedLibraryIds ?? []).Any(id => !string.IsNullOrWhiteSpace(id));
    }

    /// <summary>
    /// Tells whether a movie, series, season or episode sits in a selected library. Other kinds are never filtered,
    /// and nothing is filtered while no library is selected.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="memo">Optional cache for one batch, keyed by movie or series id.</param>
    /// <returns><c>true</c> when the plugin may use the item.</returns>
    public bool Includes(BaseItem item, Dictionary<Guid, bool>? memo = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        var selected = Selected(_config.Current);
        if (selected.Count == 0)
        {
            return true;
        }

        var key = item switch
        {
            Episode episode when !episode.SeriesId.Equals(Guid.Empty) => episode.SeriesId,
            Season season when !season.SeriesId.Equals(Guid.Empty) => season.SeriesId,
            _ => item.Id,
        };
        if (item.GetBaseItemKind() is not (BaseItemKind.Movie or BaseItemKind.Series or BaseItemKind.Season or BaseItemKind.Episode))
        {
            return true;
        }

        if (memo is not null && memo.TryGetValue(key, out var known))
        {
            return known;
        }

        var included = _library.GetLibraryIds(item).Any(id => selected.Contains(id.ToString("N")));
        if (memo is not null)
        {
            memo[key] = included;
        }

        return included;
    }

    private static HashSet<string> Selected(PluginConfiguration config)
        => (config.IncludedLibraryIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => Guid.TryParse(id, out var guid) ? guid.ToString("N") : id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
