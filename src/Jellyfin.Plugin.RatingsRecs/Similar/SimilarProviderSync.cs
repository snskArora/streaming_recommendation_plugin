#if JF12
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Hooks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RatingsRecs.Similar;

/// <summary>
/// Puts our provider first in the "similar items" provider order of the selected libraries (Jellyfin 12), at startup
/// and whenever the plugin settings are saved, through Jellyfin's own library options API. It is never removed from a
/// library: where it is not selected it returns nothing (docs/REVIEW.md PROV-1). Libraries without options for an item
/// type are left untouched (creating them would change their metadata downloaders): there our provider already runs
/// first. The status page computes where it actually runs first when it is opened (PROV-2).
/// </summary>
public sealed class SimilarProviderSync : IHostedService
{
    private readonly ILibraryManager _libraryManager;
    private readonly ISimilarItemsManager _similarItemsManager;
    private readonly IPluginConfigProvider _config;
    private readonly HookStatusRegistry _hooks;
    private readonly ILogger<SimilarProviderSync> _logger;
    private readonly Lock _lock = new();
    private bool _registered;

    /// <summary>
    /// Initializes a new instance of the <see cref="SimilarProviderSync"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="similarItemsManager">The similar items manager.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="hooks">The hook status registry.</param>
    /// <param name="logger">The logger.</param>
    public SimilarProviderSync(ILibraryManager libraryManager, ISimilarItemsManager similarItemsManager, IPluginConfigProvider config, HookStatusRegistry hooks, ILogger<SimilarProviderSync> logger)
    {
        _libraryManager = libraryManager;
        _similarItemsManager = similarItemsManager;
        _config = config;
        _hooks = hooks;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _registered = _similarItemsManager.GetSimilarItemsProviders<Movie>().Any(p => p is RatingsSimilarItemsProvider);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Rate & Recommend: could not check the similar items provider registration");
        }

        if (!_registered)
        {
            _logger.LogWarning("Rate & Recommend: Jellyfin did not register the similar items provider; library settings are left unchanged");
            _hooks.Set(SimilarProviderOrder.HookName, HookState.Failed, "Jellyfin did not register the provider: library settings are left unchanged.");
            return Task.CompletedTask;
        }

        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged += OnConfigurationChanged;
        }

        _hooks.SetLive(SimilarProviderOrder.HookName, ComputeStatus);
        Sync();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        return Task.CompletedTask;
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e) => Sync();

    private static IReadOnlyList<string> Names<T>(IEnumerable<ISimilarItemsProvider> providers) => providers.OfType<T>().Cast<ISimilarItemsProvider>().Select(p => p.Name).ToList();

    private (IReadOnlyList<string> Locals, IReadOnlyList<string> Remotes) Providers(string type)
    {
        var providers = type == "Series" ? _similarItemsManager.GetSimilarItemsProviders<Series>() : _similarItemsManager.GetSimilarItemsProviders<Movie>();
        return (Names<ILocalSimilarItemsProvider>(providers), Names<IRemoteSimilarItemsProvider>(providers));
    }

    private IEnumerable<(string Name, CollectionFolder Folder, IReadOnlyList<string> Types)> SelectedLibraries()
    {
        var config = _config.Current;
        if (!config.Enabled)
        {
            yield break;
        }

        var selected = (config.SimilarProviderLibraryIds ?? [])
            .Select(id => Guid.TryParse(id, out var guid) ? guid.ToString("N") : id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var library in _libraryManager.GetVirtualFolders())
        {
            var types = SimilarProviderOrder.ItemTypes(library.CollectionType);
            if (types.Count > 0 && Guid.TryParse(library.ItemId, out var libraryId) && selected.Contains(libraryId.ToString("N"))
                && _libraryManager.GetItemById(libraryId) is CollectionFolder folder)
            {
                yield return (library.Name, folder, types);
            }
        }
    }

    private void Sync()
    {
        lock (_lock)
        {
            try
            {
                foreach (var library in SelectedLibraries())
                {
                    try
                    {
                        PutFirst(library.Name, library.Folder, library.Types);
                    }
                    catch (Exception ex)
                    {
                        // One library failing does not stop the others (docs/REVIEW.md PROV-4); the status page shows where we are not first.
                        _logger.LogError(ex, "Rate & Recommend: could not update the similar items provider order of library {Library}", library.Name);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Rate & Recommend: could not update the similar items provider order of the libraries");
            }
        }
    }

    private void PutFirst(string name, CollectionFolder folder, IReadOnlyList<string> types)
    {
        var options = folder.GetLibraryOptions();
        var changed = false;
        foreach (var type in types)
        {
            var typeOptions = options.GetTypeOptions(type);
            if (typeOptions is null)
            {
                continue;
            }

            var (locals, remotes) = Providers(type);
            var order = SimilarProviderOrder.Apply(typeOptions.SimilarItemProviderOrder, typeOptions.SimilarItemProviders, [.. locals, .. remotes]);
            if (order is not null)
            {
                typeOptions.SimilarItemProviderOrder = order;
                changed = true;
            }
        }

        if (!changed)
        {
            return;
        }

        // The dashboard may have replaced the options meanwhile: writing ours back would undo its save (PROV-4).
        if (!ReferenceEquals(folder.GetLibraryOptions(), options))
        {
            _logger.LogWarning("Rate & Recommend: the options of library {Library} changed while updating them; save the plugin settings again", name);
            return;
        }

        folder.UpdateLibraryOptions(options);
        _logger.LogInformation("Rate & Recommend: similar items provider placed first in library {Library}", name);
    }

    private (HookState State, string Message) ComputeStatus()
    {
        var active = new List<string>();
        var notFirst = new List<string>();
        foreach (var (name, folder, types) in SelectedLibraries())
        {
            var options = folder.GetLibraryOptions();
            var first = types
                .Select(type =>
                {
                    var typeOptions = options.GetTypeOptions(type);
                    var (locals, remotes) = Providers(type);
                    return SimilarProviderOrder.FirstProvider(typeOptions?.SimilarItemProviderOrder, typeOptions?.SimilarItemProviders, locals, remotes);
                })
                .FirstOrDefault(p => !SimilarProviderOrder.IsOurs(p), SimilarProviderOrder.ProviderName);
            if (SimilarProviderOrder.IsOurs(first))
            {
                active.Add(name);
            }
            else
            {
                notFirst.Add(string.Format(CultureInfo.InvariantCulture, "{0} ({1} runs first)", name, first ?? "none"));
            }
        }

        if (active.Count == 0 && notFirst.Count == 0)
        {
            return (HookState.Disabled, "No library selected: Jellyfin's own similar items are used.");
        }

        var message = active.Count > 0 ? "Active in: " + string.Join(", ", active) + "." : "Not active in any library.";
        if (notFirst.Count > 0)
        {
            message += " Not first in " + string.Join(", ", notFirst) + ": save these settings again, or move Rate & Recommend to the top in Dashboard > Libraries.";
        }

        return (active.Count > 0 ? HookState.Active : HookState.Unavailable, message);
    }
}
#endif
