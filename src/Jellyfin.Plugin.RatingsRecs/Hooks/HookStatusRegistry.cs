using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RatingsRecs.Hooks;

/// <summary>
/// Keeps the status of every hook so that failures are logged once and shown on the settings page.
/// </summary>
public sealed class HookStatusRegistry
{
    /// <summary>Hook name of the web client injection.</summary>
    public const string WebInjection = "WebInjection";

    private readonly ConcurrentDictionary<string, HookStatus> _statuses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Func<(HookState State, string Message)>> _live = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly ILogger<HookStatusRegistry> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="HookStatusRegistry"/> class.
    /// </summary>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">The logger.</param>
    public HookStatusRegistry(TimeProvider clock, ILogger<HookStatusRegistry> logger)
    {
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Sets the status of a hook, logging state changes.
    /// </summary>
    /// <param name="name">The hook name.</param>
    /// <param name="state">The state.</param>
    /// <param name="message">The message.</param>
    public void Set(string name, HookState state, string message)
    {
        var status = new HookStatus(name, state, message, _clock.GetUtcNow().UtcDateTime);
        var previous = _statuses.GetValueOrDefault(name);
        _statuses[name] = status;
        if (previous is not null && previous.State == state && previous.Message == message)
        {
            return;
        }

        switch (state)
        {
            case HookState.Failed:
                _logger.LogWarning("Rate & Recommend hook {Hook} switched off: {Message}", name, message);
                break;
            case HookState.Unavailable:
                _logger.LogInformation("Rate & Recommend hook {Hook} unavailable: {Message}", name, message);
                break;
            default:
                _logger.LogInformation("Rate & Recommend hook {Hook}: {State}. {Message}", name, state, message);
                break;
        }
    }

    /// <summary>
    /// Makes the status of a hook computed each time it is read, for state that can change outside the plugin.
    /// A <see cref="HookState.Failed"/> status set later is kept (docs/REVIEW.md PROV-3).
    /// </summary>
    /// <param name="name">The hook name.</param>
    /// <param name="compute">Computes the state and message; an exception shows as Unavailable.</param>
    public void SetLive(string name, Func<(HookState State, string Message)> compute)
    {
        _live[name] = compute;
    }

    /// <summary>
    /// Gets the status of a hook.
    /// </summary>
    /// <param name="name">The hook name.</param>
    /// <returns>The status, or <c>null</c>.</returns>
    public HookStatus? Get(string name)
    {
        Refresh(name);
        return _statuses.GetValueOrDefault(name);
    }

    /// <summary>
    /// Gets all statuses, by name.
    /// </summary>
    /// <returns>The statuses.</returns>
    public IReadOnlyList<HookStatus> GetAll()
    {
        foreach (var name in _live.Keys)
        {
            Refresh(name);
        }

        return _statuses.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    private void Refresh(string name)
    {
        if (!_live.TryGetValue(name, out var compute) || _statuses.GetValueOrDefault(name)?.State == HookState.Failed)
        {
            return;
        }

        try
        {
            var (state, message) = compute();
            Set(name, state, message);
        }
        catch (Exception ex)
        {
            // Not Failed: that would stick, and the next read may succeed.
            Set(name, HookState.Unavailable, "Could not compute the status: " + ex.Message);
        }
    }
}
