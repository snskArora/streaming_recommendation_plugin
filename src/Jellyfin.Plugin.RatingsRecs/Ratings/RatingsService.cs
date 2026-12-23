using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Recommendations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging;
using RatingsRecs.Engine;

namespace Jellyfin.Plugin.RatingsRecs.Ratings;

/// <summary>
/// Application service behind the ratings API: validation, access checks, store and native mirror.
/// </summary>
public sealed class RatingsService
{
    private const int MaxReportedUnmatched = 20;

    private readonly IRatingStore _store;
    private readonly NativeMirror _mirror;
    private readonly ILibraryGateway _library;
    private readonly TimeProvider _clock;
    private readonly IPluginConfigProvider _config;
    private readonly ILogger<RatingsService> _logger;

    // One gate per user around "store write + native mirror": two requests must not leave native data stale.
    private readonly ConcurrentDictionary<Guid, object> _gates = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="RatingsService"/> class.
    /// </summary>
    /// <param name="store">The rating store.</param>
    /// <param name="mirror">The native mirror.</param>
    /// <param name="library">The library gateway.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="logger">The logger.</param>
    public RatingsService(IRatingStore store, NativeMirror mirror, ILibraryGateway library, TimeProvider clock, IPluginConfigProvider config, ILogger<RatingsService> logger)
    {
        _store = store;
        _mirror = mirror;
        _library = library;
        _clock = clock;
        _config = config;
        _logger = logger;
    }

    /// <summary>
    /// Gets the series rating mode in effect for a user.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>The mode.</returns>
    public SeriesRatingMode ModeOf(Guid userId) => SeriesModes.Effective(_config.Current, _store.GetPreferences(userId));

    /// <summary>
    /// Gets a rating.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemId">The item.</param>
    /// <returns>The rating or <c>null</c>.</returns>
    public RatingEntry? Get(Guid userId, Guid itemId) => _store.Get(userId, itemId);

    /// <summary>
    /// Gets several ratings.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemIds">The items.</param>
    /// <returns>Ratings of the rated items.</returns>
    public IReadOnlyDictionary<Guid, RatingEntry> GetMany(Guid userId, IEnumerable<Guid> itemIds) => _store.GetMany(userId, itemIds);

    /// <summary>
    /// Sets or changes the rating of an item the user can access.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="value">The level.</param>
    /// <param name="entry">The stored rating on success.</param>
    /// <returns>The outcome.</returns>
    public RatingOutcome Set(User user, Guid itemId, int value, out RatingEntry? entry)
        => Set(user, itemId, value, false, out entry);

    /// <summary>
    /// Sets or changes the rating of an item the user can access.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="value">The level.</param>
    /// <param name="wholeSeries">Whether a series is rated as a whole whatever the user's series mode (taste quiz).</param>
    /// <param name="entry">The stored rating on success.</param>
    /// <returns>The outcome.</returns>
    public RatingOutcome Set(User user, Guid itemId, int value, bool wholeSeries, out RatingEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(user);
        entry = null;
        if (!RatingLevels.IsValid(value))
        {
            return RatingOutcome.InvalidValue;
        }

        var item = FindVisible(user, itemId);
        if (item is null)
        {
            return RatingOutcome.NotFound;
        }

        var itemType = wholeSeries ? RateableItems.GetItemType(item) : RateableItems.GetItemType(item, ModeOf(user.Id));
        if (itemType is null)
        {
            return RatingOutcome.NotRateable;
        }

        lock (Gate(user.Id))
        {
            // A Favourite the plugin turned on with +3 is turned off again when the +3 goes (docs/REVIEW.md UDS-5);
            // one that was there before stays.
            var previous = _store.Get(user.Id, item.Id);
            var wasByPlugin = previous?.FavoriteByPlugin == true;
            var byPlugin = PluginOwnsFavorite(user, item, value, previous);
            entry = _store.SetExplicit(user.Id, item.Id, itemType, value, (item as Season)?.SeriesId, byPlugin);
            _mirror.Apply(user, item, value, clearFavorite: wasByPlugin && !byPlugin);
        }

        return RatingOutcome.Ok;
    }

    /// <summary>
    /// Removes the rating of an item.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="itemId">The item.</param>
    /// <returns>The removed rating, or <c>null</c>.</returns>
    public RatingEntry? Remove(User user, Guid itemId)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (Gate(user.Id))
        {
            var removed = _store.Remove(user.Id, itemId);
            if (removed is not null)
            {
                var item = FindVisible(user, itemId);
                if (item is not null)
                {
                    _mirror.Apply(user, item, null, clearFavorite: removed.FavoriteByPlugin);
                }
            }

            return removed;
        }
    }

    /// <summary>
    /// Converts the user's Favourite movies and series without an explicit rating into +3 ratings.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns>Counts.</returns>
    public FavoritesImportResult ImportFavorites(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var alreadyRated = 0;
        var now = _clock.GetUtcNow().UtcDateTime;
        var toImport = new List<(BaseItem Item, RatingEntry Entry)>();
        foreach (var item in _library.GetItems(user, RateableItems.Kinds, isFavorite: true))
        {
            var itemType = RateableItems.GetItemType(item);
            if (itemType is null)
            {
                continue;
            }

            var existing = _store.Get(user.Id, item.Id);
            if (existing is { IsExplicit: true })
            {
                alreadyRated++;
                continue;
            }

            toImport.Add((item, new RatingEntry
            {
                ItemId = item.Id,
                ItemType = itemType,
                Value = RatingLevels.Amazing,
                Source = RatingSources.Explicit,
                CreatedUtc = existing?.CreatedUtc ?? now,
                // Merge keeps the newer entry: never older than the implicit rating it replaces.
                UpdatedUtc = existing is not null && existing.UpdatedUtc >= now ? existing.UpdatedUtc.AddTicks(1) : now,
            }));
        }

        // One write of the rating file for the whole import (Merge), then the native mirror.
        int imported;
        lock (Gate(user.Id))
        {
            var merge = _store.Merge(user.Id, toImport.Select(i => i.Entry));
            imported = merge.Added + merge.Updated;
            foreach (var (item, _) in toImport)
            {
                if (_store.Get(user.Id, item.Id) is { IsExplicit: true, Value: RatingLevels.Amazing })
                {
                    _mirror.Apply(user, item, RatingLevels.Amazing);
                }
            }
        }

        _logger.LogInformation("Imported {Count} Favourites as +3 for user {UserId} ({Already} already rated)", imported, user.Id, alreadyRated);
        return new FavoritesImportResult(imported, alreadyRated);
    }

    /// <summary>
    /// Exports a user's ratings as CSV, with descriptive columns to re-match items elsewhere.
    /// Items the user can no longer see keep their rating but get no descriptive columns.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns>CSV text.</returns>
    public string ExportCsv(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var rows = _store.GetAll(user.Id)
            .OrderBy(e => e.CreatedUtc)
            .Select(e =>
            {
                var item = FindVisible(user, e.ItemId);
                return new RatingCsvRow
                {
                    Entry = e,
                    Name = item?.Name,
                    Year = item?.ProductionYear,
                    ImdbId = ProviderId(item, "Imdb"),
                    TmdbId = ProviderId(item, "Tmdb"),
                    TvdbId = ProviderId(item, "Tvdb"),
                };
            });
        return RatingsCsv.Write(rows);
    }

    /// <summary>
    /// Imports ratings from CSV: items are matched by id, then provider ids, then name + year;
    /// the most recent rating wins; explicit ratings are mirrored onto native user data.
    /// </summary>
    /// <param name="user">The user receiving the ratings.</param>
    /// <param name="csv">The CSV text.</param>
    /// <returns>Counts and problems.</returns>
    public CsvImportResult ImportCsv(User user, string csv)
    {
        ArgumentNullException.ThrowIfNull(user);
        var parsed = RatingsCsv.Parse(csv, _clock.GetUtcNow().UtcDateTime);
        var matcher = new Lazy<ItemMatcher>(() => new ItemMatcher(_library.GetItems(user, RateableItems.Kinds)));
        var now = _clock.GetUtcNow().UtcDateTime;
        var matched = new List<(RatingEntry Entry, BaseItem Item)>();
        var unmatched = new List<string>();

        foreach (var row in parsed.Rows)
        {
            var item = row.Entry.ItemId != Guid.Empty ? FindVisible(user, row.Entry.ItemId) : null;
            if (item is not null && !string.Equals(TypeName(item), row.Entry.ItemType, StringComparison.Ordinal))
            {
                item = null;
            }

            if (item is null && row.Entry.ItemType != "Season")
            {
                item = matcher.Value.Find(row);
            }

            if (item is null)
            {
                unmatched.Add(RatingsCsv.Echo(row.Name ?? row.Entry.ItemId.ToString()));
                continue;
            }

            var entry = row.Entry with { ItemId = item.Id };
            if (entry.UpdatedUtc == DateTime.MinValue)
            {
                entry = entry with { CreatedUtc = now, UpdatedUtc = now };
            }

            matched.Add((entry, item));
        }

        MergeResult merge;
        lock (Gate(user.Id))
        {
            // The Favourite follows the same rule as a rating given on the item's page (docs/REVIEW-2.md B-2).
            var ownedBefore = new HashSet<Guid>();
            var entries = matched.Select(m =>
            {
                var previous = _store.Get(user.Id, m.Item.Id);
                if (previous?.FavoriteByPlugin == true)
                {
                    ownedBefore.Add(m.Item.Id);
                }

                return m.Entry with { FavoriteByPlugin = m.Entry.IsExplicit && PluginOwnsFavorite(user, m.Item, m.Entry.Value, previous) };
            }).ToList();
            merge = _store.Merge(user.Id, entries);
            foreach (var (entry, item) in matched.Where(m => m.Entry.IsExplicit))
            {
                if (_store.Get(user.Id, item.Id) is { IsExplicit: true } current && current.Value == entry.Value
                    && RateableItems.GetItemType(item, SeriesRatingMode.Both) is not null)
                {
                    _mirror.Apply(user, item, current.Value, clearFavorite: ownedBefore.Contains(item.Id) && !current.FavoriteByPlugin);
                }
            }
        }

        _logger.LogInformation(
            "CSV import for user {UserId}: {Added} added, {Updated} updated, {Skipped} skipped, {Unmatched} unmatched, {Errors} invalid lines",
            user.Id,
            merge.Added,
            merge.Updated,
            merge.Skipped,
            unmatched.Count,
            parsed.Errors.Count);

        return new CsvImportResult(
            merge.Added,
            merge.Updated,
            merge.Skipped,
            unmatched.Count,
            unmatched.Take(MaxReportedUnmatched).ToList(),
            parsed.Errors.Take(MaxReportedUnmatched).ToList());
    }

    /// <summary>
    /// Copies the explicit rating of a series onto its seasons that have no explicit rating yet
    /// (offered when switching to the per-season mode, docs/DESIGN.md section 4.1).
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="seriesId">The series.</param>
    /// <param name="copied">How many seasons received the rating.</param>
    /// <returns>The outcome.</returns>
    public RatingOutcome CopySeriesRatingToSeasons(User user, Guid seriesId, out int copied)
    {
        ArgumentNullException.ThrowIfNull(user);
        copied = 0;
        if (!SeriesModes.SeasonsRateable(ModeOf(user.Id)))
        {
            return RatingOutcome.NotRateable;
        }

        var series = FindVisible(user, seriesId);
        if (series is null || series.GetBaseItemKind() != BaseItemKind.Series)
        {
            return RatingOutcome.NotFound;
        }

        if (_store.Get(user.Id, seriesId) is not { IsExplicit: true } seriesRating)
        {
            return RatingOutcome.InvalidValue;
        }

        var seasons = _library.GetItems(user, [BaseItemKind.Season]).OfType<Season>().Where(s => s.SeriesId == seriesId).ToList();
        lock (Gate(user.Id))
        {
            foreach (var season in seasons)
            {
                var previous = _store.Get(user.Id, season.Id);
                if (previous is { IsExplicit: true })
                {
                    continue;
                }

                // Same Favourite rule as a rating given on the season's page (docs/REVIEW-2.md B-3).
                _store.SetExplicit(user.Id, season.Id, "Season", seriesRating.Value, seriesId, PluginOwnsFavorite(user, season, seriesRating.Value, previous));
                _mirror.Apply(user, season, seriesRating.Value);
                copied++;
            }
        }

        return RatingOutcome.Ok;
    }

    private static string? ProviderId(BaseItem? item, string key)
        => item?.ProviderIds is { } ids && ids.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    private static string? TypeName(BaseItem item) => RateableItems.GetItemType(item, SeriesRatingMode.Both);

    private object Gate(Guid userId) => _gates.GetOrAdd(userId, _ => new object());

    // A +3 owns the Favourite when the option is on and the heart was off, or already its own (docs/REVIEW.md UDS-5).
    private bool PluginOwnsFavorite(User user, BaseItem item, int value, RatingEntry? previous)
        => value == RatingLevels.Amazing && _config.Current.AmazingSetsFavorite
            && (previous?.FavoriteByPlugin == true || !_mirror.IsFavorite(user, item));

    private BaseItem? FindVisible(User user, Guid itemId)
    {
        var item = _library.GetItem(itemId);
        return item is not null && _library.IsVisible(item, user) ? item : null;
    }

    private sealed class ItemMatcher
    {
        private readonly Dictionary<string, BaseItem> _byKey = new(StringComparer.OrdinalIgnoreCase);

        public ItemMatcher(IReadOnlyList<BaseItem> items)
        {
            foreach (var item in items)
            {
                var type = TypeName(item);
                foreach (var provider in new[] { "Imdb", "Tmdb", "Tvdb" })
                {
                    var id = ProviderId(item, provider);
                    if (id is not null)
                    {
                        _byKey.TryAdd(type + "|" + provider + "|" + id, item);
                    }
                }

                _byKey.TryAdd(type + "|name|" + item.Name + "|" + item.ProductionYear, item);
            }
        }

        public BaseItem? Find(RatingCsvRow row)
        {
            var type = row.Entry.ItemType;
            foreach (var (provider, id) in new[] { ("Imdb", row.ImdbId), ("Tmdb", row.TmdbId), ("Tvdb", row.TvdbId) })
            {
                if (id is not null && _byKey.TryGetValue(type + "|" + provider + "|" + id, out var byProvider))
                {
                    return byProvider;
                }
            }

            return row.Name is not null && _byKey.TryGetValue(type + "|name|" + row.Name + "|" + row.Year, out var byName) ? byName : null;
        }
    }
}
