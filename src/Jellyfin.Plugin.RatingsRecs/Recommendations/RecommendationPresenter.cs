using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs.Api;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.RatingsRecs.Recommendations;

/// <summary>
/// Serves recommendations from the cache (never computes): filters by type, drops items rated or watched
/// since the last computation and items the user can no longer access, and converts to <c>BaseItemDto</c>.
/// </summary>
public sealed class RecommendationPresenter
{
    /// <summary>The largest page size.</summary>
    public const int MaxLimit = 200;

    private readonly RecommendationService _service;
    private readonly RecomputeScheduler _scheduler;
    private readonly ILibraryGateway _library;
    private readonly IUserDataGateway _userData;
    private readonly IRatingStore _store;
    private readonly IDtoService _dtoService;
    private readonly IPluginConfigProvider _config;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecommendationPresenter"/> class.
    /// </summary>
    /// <param name="service">The recommendation service.</param>
    /// <param name="scheduler">The recompute scheduler.</param>
    /// <param name="library">The library gateway.</param>
    /// <param name="userData">The user data gateway.</param>
    /// <param name="store">The rating store.</param>
    /// <param name="dtoService">The DTO service.</param>
    /// <param name="config">The configuration.</param>
    public RecommendationPresenter(RecommendationService service, RecomputeScheduler scheduler, ILibraryGateway library, IUserDataGateway userData, IRatingStore store, IDtoService dtoService, IPluginConfigProvider config)
    {
        _service = service;
        _scheduler = scheduler;
        _library = library;
        _userData = userData;
        _store = store;
        _dtoService = dtoService;
        _config = config;
    }

    /// <summary>
    /// Gets a page of recommendations.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="startIndex">The first index.</param>
    /// <param name="type">"Movie", "Series" or <c>null</c> for both.</param>
    /// <param name="dtoOptions">The DTO fields; <c>null</c> for the plugin's own short set.</param>
    /// <returns>The response.</returns>
    public RecommendationsResponse Recommendations(User user, int limit, int startIndex, string? type, DtoOptions? dtoOptions = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        var cached = _service.Get(user.Id);
        if (cached is null)
        {
            _scheduler.EnsureComputed(user.Id);
            return new RecommendationsResponse { Status = "Computing" };
        }

        var rated = _store.GetAll(user.Id).Select(r => r.ItemId).ToHashSet();
        var eligible = cached.Ranked
            .Where(s => !rated.Contains(s.ItemId))
            .Where(s => type is null || string.Equals(cached.Kinds.GetValueOrDefault(s.ItemId), type, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Skipped items are not loaded: a page may shift by the few items hidden or watched since the computation.
        var page = new List<(BaseItem Item, ExplanationDto Explanation)>();
        foreach (var scored in eligible.Skip(startIndex))
        {
            if (page.Count >= Math.Clamp(limit, 1, MaxLimit))
            {
                break;
            }

            var item = Visible(user, scored.ItemId);
            if (item is not null)
            {
                page.Add((item, ExplanationDto.From(item.Id, scored.Explanation)));
            }
        }

        return new RecommendationsResponse
        {
            Items = ToDtos(user, page.Select(p => p.Item).ToList(), dtoOptions),
            Explanations = page.Select(p => p.Explanation).ToList(),
            TotalRecordCount = eligible.Count,
            StartIndex = startIndex,
            ComputedUtc = cached.ComputedUtc,
            IsColdStart = cached.IsColdStart,
            ExplicitRatingCount = cached.ExplicitRatingCount,
        };
    }

    /// <summary>
    /// Gets the "Rate these" items: watched but not rated, most recently watched first (computed in the background
    /// from Jellyfin's played state; items rated since then are left out at once). Empty when there is nothing to rate.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="limit">The number of items.</param>
    /// <param name="type">"Movie", "Series" (series and seasons) or <c>null</c> for everything.</param>
    /// <returns>The response.</returns>
    public RecommendationsResponse RateThese(User user, int limit, string? type = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        var ratings = _store.GetAll(user.Id);
        var explicitCount = ratings.Count(r => r.IsExplicit);
        var cached = _service.Get(user.Id);
        if (cached is null)
        {
            _scheduler.EnsureComputed(user.Id);
            return new RecommendationsResponse { Status = "Computing", ExplicitRatingCount = explicitCount };
        }

        // The series mode may have changed since the computation (it is recomputed 30 s later): never offer a
        // series or a season the current mode cannot rate.
        var mode = SeriesModes.Effective(_config.Current, _store.GetPreferences(user.Id));
        var rated = ratings.Select(r => r.ItemId).ToHashSet();
        var remaining = cached.RateThese.Where(id => !rated.Contains(id)).ToList();
        var items = new List<BaseItem>();
        foreach (var id in RateTheseCandidates(remaining, cached.Kinds, mode, type))
        {
            if (items.Count >= Math.Clamp(limit, 1, MaxLimit))
            {
                break;
            }

            var item = _library.GetItem(id);
            if (item is not null && _library.IsVisible(item, user))
            {
                items.Add(item);
            }
        }

        return new RecommendationsResponse
        {
            Items = ToDtos(user, items),
            TotalRecordCount = remaining.Count,
            ComputedUtc = cached.ComputedUtc,
            // The engine's own count (series-mode aware), like the other endpoints (docs/REVIEW.md ENG-3).
            IsColdStart = cached.IsColdStart,
            ExplicitRatingCount = cached.ExplicitRatingCount,
        };
    }

    /// <summary>
    /// Filters "Rate these" ids by kind and series mode with the kinds known from the computation, before any item is
    /// loaded: the work of a request grows with the limit, not with the length of the list (docs/REVIEW.md PERF-5).
    /// </summary>
    /// <param name="ids">The ids, in order.</param>
    /// <param name="kinds">"Movie" or "Series" per id; seasons are not listed.</param>
    /// <param name="mode">The current series mode.</param>
    /// <param name="type">"Movie", "Series" (series and seasons) or <c>null</c>.</param>
    /// <returns>The ids that may be shown, lazily.</returns>
    public static IEnumerable<Guid> RateTheseCandidates(IEnumerable<Guid> ids, IReadOnlyDictionary<Guid, string> kinds, global::RatingsRecs.Engine.SeriesRatingMode mode, string? type)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(kinds);
        foreach (var id in ids)
        {
            var kind = kinds.GetValueOrDefault(id) ?? "Season";
            var isTv = kind != "Movie";
            if ((kind == "Series" && !SeriesModes.SeriesRateable(mode))
                || (kind == "Season" && !SeriesModes.SeasonsRateable(mode))
                || (string.Equals(type, "Movie", StringComparison.OrdinalIgnoreCase) && isTv)
                || (string.Equals(type, "Series", StringComparison.OrdinalIgnoreCase) && !isTv))
            {
                continue;
            }

            yield return id;
        }
    }

    /// <summary>
    /// Gets the items similar to an open item, ranked with the user's taste (from the cached profile).
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="itemId">The open item.</param>
    /// <param name="limit">The number of items.</param>
    /// <returns>The response, or <c>null</c> if the item does not exist or is not accessible.</returns>
    public RecommendationsResponse? Similar(User user, Guid itemId, int limit)
    {
        ArgumentNullException.ThrowIfNull(user);
        var source = _library.GetItem(itemId);
        if (source is null || !_library.IsVisible(source, user))
        {
            return null;
        }

        var cached = _service.Get(user.Id);
        if (cached?.Context is null)
        {
            _scheduler.EnsureComputed(user.Id);
            return new RecommendationsResponse { Status = "Computing" };
        }

        // Ratings given since the last computation count too: a negatively rated item never appears.
        var negative = LiveNegatives(user.Id).Keys.ToHashSet();
        var take = Math.Clamp(limit, 1, MaxLimit);
        var page = new List<(BaseItem Item, ExplanationDto Explanation)>();
        foreach (var scored in global::RatingsRecs.Engine.SimilarRanker.Rank(cached.Context, itemId, take + negative.Count + 10))
        {
            if (page.Count >= take)
            {
                break;
            }

            if (negative.Contains(scored.ItemId))
            {
                continue;
            }

            var item = _library.GetItem(scored.ItemId);
            if (item is not null && _library.IsVisible(item, user))
            {
                page.Add((item, ExplanationDto.From(item.Id, scored.Explanation)));
            }
        }

        return new RecommendationsResponse
        {
            Items = ToDtos(user, page.Select(p => p.Item).ToList()),
            Explanations = page.Select(p => p.Explanation).ToList(),
            TotalRecordCount = page.Count,
            ComputedUtc = cached.ComputedUtc,
            IsColdStart = cached.IsColdStart,
            ExplicitRatingCount = cached.ExplicitRatingCount,
        };
    }

    /// <summary>
    /// Items for the Jellyfin 12 "similar items" provider: similar items ranked with the user's taste, filled up to the
    /// limit with the other items of the same kind and, only if still short, the negatively rated ones (last).
    /// Served from the cached context (never computes).
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="source">The open item.</param>
    /// <param name="limit">How many items Jellyfin asked for.</param>
    /// <param name="excludeIds">Ids Jellyfin asked to leave out.</param>
    /// <returns>The items, or <c>null</c> while the recommendations are being computed.</returns>
    public IReadOnlyList<BaseItem>? ProviderItems(User user, BaseItem source, int limit, IReadOnlyCollection<Guid>? excludeIds)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(source);
        var cached = _service.Get(user.Id);
        if (cached?.Context is null)
        {
            _scheduler.EnsureComputed(user.Id);
            return null;
        }

        var exclude = excludeIds is null ? [] : excludeIds.ToHashSet();
        var liveNegatives = LiveNegatives(user.Id);
        // No upper cap: what we leave out Jellyfin fills with providers that ignore ratings (docs/REVIEW.md PROV-7).
        var take = Math.Max(limit, 1);
        var items = new List<BaseItem>();
        foreach (var id in global::RatingsRecs.Engine.SimilarRanker.OrderForProvider(cached.Context, source.Id, liveNegatives))
        {
            if (items.Count >= take)
            {
                break;
            }

            if (exclude.Contains(id))
            {
                continue;
            }

            var item = _library.GetItem(id);
            if (item is not null && _library.IsVisible(item, user))
            {
                items.Add(item);
            }
        }

        return items;
    }

    /// <summary>
    /// Reorders a list chosen by Jellyfin with the user's taste and drops negatively rated items (cached context only).
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="itemIds">The items, in Jellyfin's order.</param>
    /// <returns>The new order, or <c>null</c> while the recommendations are being computed.</returns>
    public IReadOnlyList<Guid>? ReorderByTaste(User user, IReadOnlyList<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(user);
        var cached = _service.Get(user.Id);
        if (cached?.Context is null)
        {
            _scheduler.EnsureComputed(user.Id);
            return null;
        }

        var liveNegatives = LiveNegatives(user.Id);
        return global::RatingsRecs.Engine.TasteOrder.Order(cached.Context, itemIds, liveNegatives);
    }

    private Dictionary<Guid, double> LiveNegatives(Guid userId)
    {
        var config = _config.Current;
        return _store.GetAll(userId)
            .Select(r => (r.ItemId, Score: EngineSettingsFactory.LevelValue(config, r.Value)))
            .Where(r => r.Score < 0)
            .ToDictionary(r => r.ItemId, r => r.Score);
    }

    private BaseItem? Visible(User user, Guid id)
    {
        var item = _library.GetItem(id);
        if (item is null || !_library.IsVisible(item, user))
        {
            return null;
        }

        // Watched since the last computation: not a candidate any more.
        return _userData.Get(user, item)?.Played == true ? null : item;
    }

    private IReadOnlyList<MediaBrowser.Model.Dto.BaseItemDto> ToDtos(User user, IReadOnlyList<BaseItem> items, DtoOptions? dtoOptions = null)
    {
        if (items.Count == 0)
        {
            return [];
        }

        var options = dtoOptions ?? new DtoOptions
        {
            Fields = [ItemFields.PrimaryImageAspectRatio, ItemFields.Genres, ItemFields.Overview],
            EnableImages = true,
            EnableUserData = true,
            ImageTypeLimit = 1,
            ImageTypes = [ImageType.Primary, ImageType.Thumb, ImageType.Backdrop],
        };
        return _dtoService.GetBaseItemDtos(items, options, user);
    }
}
