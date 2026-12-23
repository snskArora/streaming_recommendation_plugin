using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs.Compat;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.RatingsRecs.Libraries;

/// <summary>
/// The library gateway every plugin service uses: items outside the selected libraries are not listed and count as not
/// visible, so ratings, recommendations and lists all leave them out.
/// </summary>
public sealed class ScopedLibraryGateway : ILibraryGateway
{
    private readonly ILibraryGateway _inner;
    private readonly LibraryScope _scope;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScopedLibraryGateway"/> class.
    /// </summary>
    /// <param name="inner">The unfiltered gateway.</param>
    /// <param name="scope">The library scope.</param>
    public ScopedLibraryGateway(ILibraryGateway inner, LibraryScope scope)
    {
        _inner = inner;
        _scope = scope;
    }

    /// <inheritdoc />
    public BaseItem? GetItem(Guid id) => _inner.GetItem(id);

    /// <inheritdoc />
    public bool IsVisible(BaseItem item, User user) => _inner.IsVisible(item, user) && _scope.Includes(item);

    /// <inheritdoc />
    public IReadOnlyList<BaseItem> GetItems(User? user, IReadOnlyList<BaseItemKind> kinds, bool? isFavorite = null, bool? isPlayed = null, bool? isResumable = null, bool withUserData = true)
    {
        var items = _inner.GetItems(user, kinds, isFavorite, isPlayed, isResumable, withUserData);
        if (!_scope.Active)
        {
            return items;
        }

        var memo = new Dictionary<Guid, bool>();
        return items.Where(item => _scope.Includes(item, memo)).ToList();
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> GetPeople(IReadOnlyList<BaseItem> items) => _inner.GetPeople(items);

    /// <inheritdoc />
    public IReadOnlyList<Guid> GetLibraryIds(BaseItem item) => _inner.GetLibraryIds(item);
}
