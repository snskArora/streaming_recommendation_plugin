using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.RatingsRecs.Similar;

/// <summary>
/// Position of our provider in a library's "similar items" provider order (Jellyfin 12).
/// Jellyfin always runs every local similar-items provider, one after the other in the configured order, and stops
/// as soon as it has enough items: ours only has an effect when it comes first. See docs/NOTES.md (M5).
/// </summary>
public static class SimilarProviderOrder
{
    /// <summary>The provider name shown in the library settings and stored in the order.</summary>
    public const string ProviderName = "Rate & Recommend";

    /// <summary>The hook name on the status page.</summary>
    public const string HookName = "SimilarProvider";

    /// <summary>
    /// Computes the order that puts our provider first for one item type of a selected library.
    /// Jellyfin orders by <c>SimilarItemProviderOrder</c>, or by <c>SimilarItemProviders</c> when the order is empty.
    /// Every available provider is listed: the library editor moves a provider missing from the order to the top
    /// (docs/REVIEW.md PROV-2). The provider is never removed from a library (PROV-1): where it is not selected it returns nothing.
    /// </summary>
    /// <param name="order">The current <c>SimilarItemProviderOrder</c>.</param>
    /// <param name="enabledProviders">The current <c>SimilarItemProviders</c>.</param>
    /// <param name="available">The names of the providers Jellyfin has for the type: locals first, then remotes.</param>
    /// <returns>The new order, or <c>null</c> when nothing has to change.</returns>
    public static string[]? Apply(IReadOnlyList<string>? order, IReadOnlyList<string>? enabledProviders, IReadOnlyList<string> available)
    {
        ArgumentNullException.ThrowIfNull(available);
        order ??= [];
        var current = order.Count > 0 ? order : (enabledProviders ?? []);
        var others = current.Concat(available).Where(n => !IsOurs(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (order.Count > 0 && IsOurs(order[0]) && order.Skip(1).SequenceEqual(others, StringComparer.Ordinal))
        {
            return null;
        }

        return [ProviderName, .. others];
    }

    /// <summary>
    /// The provider Jellyfin runs first for one item type of a library, with the rule of its <c>SimilarItemsManager</c>:
    /// locals always run, remotes only when enabled; sorted by position in the order (or in the enabled list when the
    /// order is empty), unlisted last, ties kept in the order locals then remotes.
    /// </summary>
    /// <param name="order">The <c>SimilarItemProviderOrder</c> (<c>null</c> without TypeOptions).</param>
    /// <param name="enabledProviders">The <c>SimilarItemProviders</c> (<c>null</c> without TypeOptions).</param>
    /// <param name="locals">The local provider names, in registration order.</param>
    /// <param name="remotes">The remote provider names, in registration order.</param>
    /// <returns>The first provider name, or <c>null</c> when none runs.</returns>
    public static string? FirstProvider(IReadOnlyList<string>? order, IReadOnlyList<string>? enabledProviders, IReadOnlyList<string> locals, IReadOnlyList<string> remotes)
    {
        ArgumentNullException.ThrowIfNull(locals);
        ArgumentNullException.ThrowIfNull(remotes);
        var enabled = enabledProviders ?? [];
        var key = order is { Count: > 0 } ? order : enabled;
        return locals
            .Concat(remotes.Where(r => enabled.Contains(r, StringComparer.OrdinalIgnoreCase)))
            .OrderBy(name => Position(key, name))
            .FirstOrDefault();
    }

    /// <summary>
    /// Whether a provider name is ours.
    /// </summary>
    /// <param name="name">The provider name.</param>
    /// <returns><c>true</c> for our provider.</returns>
    public static bool IsOurs(string? name) => string.Equals(name, ProviderName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The item types our provider serves in a library of the given type.
    /// </summary>
    /// <param name="collectionType">The library type (<c>null</c> = mixed content).</param>
    /// <returns>"Movie" and/or "Series".</returns>
    public static IReadOnlyList<string> ItemTypes(CollectionTypeOptions? collectionType) => collectionType switch
    {
        CollectionTypeOptions.movies => ["Movie"],
        CollectionTypeOptions.tvshows => ["Series"],
        CollectionTypeOptions.mixed or null => ["Movie", "Series"],
        _ => [],
    };

    private static int Position(IReadOnlyList<string> key, string name)
    {
        for (var i = 0; i < key.Count; i++)
        {
            if (string.Equals(key[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return int.MaxValue;
    }
}
