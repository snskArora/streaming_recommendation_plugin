using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RatingsRecs.Ratings;

/// <summary>
/// JSON-file rating store: one file per user (<c>&lt;userId&gt;.json</c>), atomic writes
/// (flushed temporary file + rename, previous file kept as <c>.bak</c> and used if the main one is unreadable)
/// and one lock per user. Files are cached in memory after the first read.
/// </summary>
public sealed class RatingStore : IRatingStore
{
    /// <summary>
    /// The schema version written by this code.
    /// </summary>
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _directory;
    private readonly ILogger<RatingStore> _logger;
    private readonly TimeProvider _clock;
    // Lazy: GetOrAdd may run the factory in parallel, and reading a corrupt file moves it aside (docs/REVIEW.md FILE-4).
    private readonly ConcurrentDictionary<Guid, Lazy<UserRatings>> _users = new();
    private int _orphansCleaned;

    /// <summary>
    /// Initializes a new instance of the <see cref="RatingStore"/> class.
    /// </summary>
    /// <param name="directory">The directory holding one JSON file per user.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="clock">The clock.</param>
    public RatingStore(string directory, ILogger<RatingStore> logger, TimeProvider clock)
    {
        _directory = directory;
        _logger = logger;
        _clock = clock;

        // No I/O here: the store is built while Jellyfin starts, and an exception would stop it (docs/REVIEW.md FILE-5).
        // The folder is created by the first save.
    }

    /// <inheritdoc />
    public event EventHandler<RatingsChangedEventArgs>? RatingsChanged;

    /// <inheritdoc />
    public RatingEntry? Get(Guid userId, Guid itemId)
    {
        var user = Load(userId);
        var gate = user.Gate;
        lock (gate)
        {
            return user.Ratings.TryGetValue(itemId, out var entry) ? entry : null;
        }
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<Guid, RatingEntry> GetMany(Guid userId, IEnumerable<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var user = Load(userId);
        var result = new Dictionary<Guid, RatingEntry>();
        var gate = user.Gate;
        lock (gate)
        {
            foreach (var id in itemIds)
            {
                if (user.Ratings.TryGetValue(id, out var entry))
                {
                    result[id] = entry;
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public IReadOnlyList<RatingEntry> GetAll(Guid userId)
    {
        var user = Load(userId);
        var gate = user.Gate;
        lock (gate)
        {
            return user.Ratings.Values.ToList();
        }
    }

    /// <inheritdoc />
    public RatingEntry SetExplicit(Guid userId, Guid itemId, string itemType, int value, Guid? seriesId = null, bool favoriteByPlugin = false)
    {
        ValidateLevel(value);
        var user = Load(userId);
        RatingEntry entry;
        var gate = user.Gate;
        lock (gate)
        {
            EnsureWritable(user);
            var undo = user.Snapshot();
            var now = _clock.GetUtcNow().UtcDateTime;
            user.Ratings.TryGetValue(itemId, out var existing);
            entry = new RatingEntry
            {
                ItemId = itemId,
                ItemType = itemType,
                Value = value,
                Source = RatingSources.Explicit,
                CreatedUtc = existing?.CreatedUtc ?? now,
                UpdatedUtc = now,
                SeriesId = seriesId,
                FavoriteByPlugin = favoriteByPlugin,
            };
            user.Ratings[itemId] = entry;
            Save(userId, user, undo);
        }

        OnChanged(userId);
        return entry;
    }

    /// <inheritdoc />
    public RatingEntry? SetImplicit(Guid userId, Guid itemId, string itemType, int value, Guid? seriesId = null)
    {
        ValidateLevel(value);
        var user = Load(userId);
        RatingEntry entry;
        var gate = user.Gate;
        lock (gate)
        {
            if (user.Ratings.TryGetValue(itemId, out var existing) && existing.IsExplicit)
            {
                return null;
            }

            if (existing is not null && existing.Value == value)
            {
                return existing;
            }

            EnsureWritable(user);
            var undo = user.Snapshot();
            var now = _clock.GetUtcNow().UtcDateTime;
            entry = new RatingEntry
            {
                ItemId = itemId,
                ItemType = itemType,
                Value = value,
                Source = RatingSources.Implicit,
                CreatedUtc = existing?.CreatedUtc ?? now,
                UpdatedUtc = now,
                SeriesId = seriesId,
            };
            user.Ratings[itemId] = entry;
            Save(userId, user, undo);
        }

        OnChanged(userId);
        return entry;
    }

    /// <inheritdoc />
    public RatingEntry? Remove(Guid userId, Guid itemId)
    {
        var user = Load(userId);
        RatingEntry? removed;
        var gate = user.Gate;
        lock (gate)
        {
            if (!user.Ratings.TryGetValue(itemId, out removed))
            {
                return null;
            }

            EnsureWritable(user);
            var undo = user.Snapshot();
            user.Ratings.Remove(itemId);
            Save(userId, user, undo);
        }

        OnChanged(userId);
        return removed;
    }

    /// <inheritdoc />
    public bool ClearFavoriteByPlugin(Guid userId, Guid itemId)
    {
        var user = Load(userId);
        var gate = user.Gate;
        lock (gate)
        {
            if (!user.Ratings.TryGetValue(itemId, out var existing) || !existing.FavoriteByPlugin)
            {
                return false;
            }

            EnsureWritable(user);
            var undo = user.Snapshot();
            user.Ratings[itemId] = existing with { FavoriteByPlugin = false };
            Save(userId, user, undo);
        }

        // Nothing the engine reads changed: no RatingsChanged, no recomputation.
        return true;
    }

    /// <inheritdoc />
    public bool RemoveImplicit(Guid userId, Guid itemId)
    {
        var user = Load(userId);
        var gate = user.Gate;
        lock (gate)
        {
            if (!user.Ratings.TryGetValue(itemId, out var existing) || existing.IsExplicit)
            {
                return false;
            }

            EnsureWritable(user);
            var undo = user.Snapshot();
            user.Ratings.Remove(itemId);
            Save(userId, user, undo);
        }

        OnChanged(userId);
        return true;
    }

    /// <inheritdoc />
    public MergeResult Merge(Guid userId, IEnumerable<RatingEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var user = Load(userId);
        int added = 0, updated = 0, skipped = 0;
        var gate = user.Gate;
        lock (gate)
        {
            EnsureWritable(user);
            var undo = user.Snapshot();
            foreach (var incoming in entries)
            {
                if (!RatingLevels.IsValid(incoming.Value) || incoming.ItemId == Guid.Empty || !IsKnownSource(incoming.Source))
                {
                    skipped++;
                    continue;
                }

                var normalized = incoming with
                {
                    CreatedUtc = DateTime.SpecifyKind(incoming.CreatedUtc, DateTimeKind.Utc),
                    UpdatedUtc = DateTime.SpecifyKind(incoming.UpdatedUtc, DateTimeKind.Utc),
                };

                if (!user.Ratings.TryGetValue(normalized.ItemId, out var existing))
                {
                    user.Ratings[normalized.ItemId] = normalized;
                    added++;
                    continue;
                }

                var implicitOverExplicit = existing.IsExplicit && !normalized.IsExplicit;
                if (implicitOverExplicit || normalized.UpdatedUtc <= existing.UpdatedUtc)
                {
                    skipped++;
                    continue;
                }

                user.Ratings[normalized.ItemId] = normalized with
                {
                    CreatedUtc = existing.CreatedUtc < normalized.CreatedUtc ? existing.CreatedUtc : normalized.CreatedUtc,
                };
                updated++;
            }

            if (added + updated > 0)
            {
                Save(userId, user, undo);
            }
        }

        if (added + updated > 0)
        {
            OnChanged(userId);
        }

        return new MergeResult(added, updated, skipped);
    }

    /// <inheritdoc />
    public UserPreferences GetPreferences(Guid userId)
    {
        var user = Load(userId);
        var gate = user.Gate;
        lock (gate)
        {
            return user.Preferences;
        }
    }

    /// <inheritdoc />
    public void SetPreferences(Guid userId, UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var user = Load(userId);
        var gate = user.Gate;
        lock (gate)
        {
            EnsureWritable(user);
            var undo = user.Snapshot();
            user.Preferences = preferences;
            Save(userId, user, undo);
        }

        OnChanged(userId);
    }

    /// <inheritdoc />
    public UserPreferences UpdatePreferences(Guid userId, Func<UserPreferences, UserPreferences> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var user = Load(userId);
        UserPreferences updated;
        bool modeChanged;
        var gate = user.Gate;
        lock (gate)
        {
            var current = user.Preferences;
            updated = change(current) ?? throw new ArgumentException("The change gave no preferences.", nameof(change));
            if (updated == current)
            {
                return current;
            }

            EnsureWritable(user);
            var undo = user.Snapshot();
            user.Preferences = updated;
            Save(userId, user, undo);
            modeChanged = !string.Equals(current.SeriesMode, updated.SeriesMode, StringComparison.Ordinal);
        }

        if (modeChanged)
        {
            OnChanged(userId);
        }

        return updated;
    }

    /// <inheritdoc />
    public void DeleteUser(Guid userId)
    {
        // A save already holding the user's lock finishes first, then the files go and later writes are refused: the
        // save must not write the file back after the delete (docs/REVIEW-2.md A-3).
        if (_users.TryRemove(userId, out var lazy) && lazy.IsValueCreated)
        {
            var user = lazy.Value;
            var gate = user.Gate;
            lock (gate)
            {
                user.ReadOnlyReason = "The user has been deleted.";
                DeleteFiles(userId);
            }
        }
        else
        {
            DeleteFiles(userId);
        }

        _logger.LogInformation("Deleted the rating files of deleted user {UserId}", userId);
    }

    private void DeleteFiles(Guid userId)
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }

        // <id>.json, <id>.json.bak and <id>.json.corrupt-*: nothing of a deleted user is kept (docs/REVIEW.md FILE-7).
        foreach (var file in Directory.EnumerateFiles(_directory, userId.ToString("D", CultureInfo.InvariantCulture) + ".json*"))
        {
            TryDelete(file);
        }
    }

    private static bool IsKnownSource(string source)
        => source is RatingSources.Explicit or RatingSources.Implicit;

    private static void ValidateLevel(int value)
    {
        if (!RatingLevels.IsValid(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Rating must be -3, -1, 1 or 3.");
        }
    }

    private static void EnsureWritable(UserRatings user)
    {
        if (user.ReadOnlyReason is not null)
        {
            throw new ReadOnlyRatingsException(user.ReadOnlyReason);
        }
    }

    private static string BackupPath(string path) => path + ".bak";

    private string FilePath(Guid userId) => Path.Combine(_directory, userId.ToString("D", CultureInfo.InvariantCulture) + ".json");

    private UserRatings Load(Guid userId)
    {
        var lazy = _users.GetOrAdd(userId, id => new Lazy<UserRatings>(() => ReadFromDisk(id), LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return lazy.Value;
        }
        catch
        {
            // A Lazy keeps its exception: drop it so the next request reads the file again.
            _users.TryRemove(new KeyValuePair<Guid, Lazy<UserRatings>>(userId, lazy));
            throw;
        }
    }

    private UserRatings ReadFromDisk(Guid userId)
    {
        var path = FilePath(userId);
        if (!File.Exists(path))
        {
            return new UserRatings();
        }

        var user = TryRead(path);
        if (user is not null)
        {
            return user;
        }

        var aside = path + ".corrupt-" + _clock.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        File.Move(path, aside, true);
        var backup = BackupPath(path);
        user = File.Exists(backup) ? TryRead(backup) : null;
        if (user is not null)
        {
            _logger.LogWarning("Rating file {Path} is unreadable; moved to {Aside} and restored {Count} ratings from {Backup}", path, aside, user.Ratings.Count, backup);
            return user;
        }

        _logger.LogError("Rating file {Path} is unreadable and has no usable backup; moved to {Aside} and starting empty for this user", path, aside);
        return new UserRatings();
    }

    private UserRatings? TryRead(string path)
    {
        var user = new UserRatings();
        var text = File.ReadAllText(path);

        // A file from a newer plugin is never moved aside or overwritten, even when this version cannot read it
        // (docs/REVIEW.md FILE-2): going back to an older plugin must not lose the ratings.
        var version = SchemaVersionOf(text);
        if (version > CurrentSchemaVersion)
        {
            user.ReadOnlyReason = string.Format(
                CultureInfo.InvariantCulture,
                "Rating file {0} has schema version {1}, newer than supported {2}: it is read-only. Update the plugin.",
                path,
                version,
                CurrentSchemaVersion);
            _logger.LogWarning("{Reason}", user.ReadOnlyReason);
        }

        try
        {
            var file = JsonSerializer.Deserialize<RatingFile>(text, JsonOptions)
                ?? throw new JsonException("Empty rating file.");
            user.Preferences = file.Preferences ?? new UserPreferences();
            foreach (var entry in file.Ratings ?? new List<RatingEntry>())
            {
                // A hand-edited file may hold nulls or invalid values: skip them instead of failing every request.
                if (entry is null || entry.ItemId == Guid.Empty || string.IsNullOrEmpty(entry.ItemType) || !RatingLevels.IsValid(entry.Value) || !IsKnownSource(entry.Source))
                {
                    _logger.LogWarning("Skipped an invalid entry in rating file {Path}", path);
                    continue;
                }

                user.Ratings[entry.ItemId] = entry with
                {
                    CreatedUtc = DateTime.SpecifyKind(entry.CreatedUtc, DateTimeKind.Utc),
                    UpdatedUtc = DateTime.SpecifyKind(entry.UpdatedUtc, DateTimeKind.Utc),
                };
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            if (user.ReadOnlyReason is not null)
            {
                _logger.LogWarning(ex, "Rating file {Path} from a newer plugin cannot be read by this version; it is left untouched", path);
                return new UserRatings { ReadOnlyReason = user.ReadOnlyReason };
            }

            _logger.LogError(ex, "Rating file {Path} is unreadable", path);
            return null;
        }

        return user;
    }

    private static int SchemaVersionOf(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("schemaVersion", out var version)
                && version.TryGetInt32(out var number))
            {
                return number;
            }

            return 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private void Save(Guid userId, UserRatings user, Action undo)
    {
        var path = FilePath(userId);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var file = new RatingFile
        {
            SchemaVersion = CurrentSchemaVersion,
            UserId = userId,
            Ratings = user.Ratings.Values.OrderBy(r => r.CreatedUtc).ThenBy(r => r.ItemId).ToList(),
            Preferences = user.Preferences.SeriesMode is null && user.Preferences.Quiz is null ? null : user.Preferences,
        };

        try
        {
            Directory.CreateDirectory(_directory);
            CleanOrphansOnce();

            // Data on disk before the rename, so a crash leaves the old file or the new one, never an empty one.
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, file, JsonOptions);
                stream.Flush(true);
            }

            if (File.Exists(path))
            {
                File.Copy(path, BackupPath(path), true);
            }

            File.Move(temp, path, true);
        }
        catch
        {
            // Memory must keep matching the file on disk.
            undo();
            TryDelete(temp);
            throw;
        }
    }

    // Temporary files of a save interrupted by a crash: removed once per run, at the first save (FILE-7).
    private void CleanOrphansOnce()
    {
        if (Interlocked.Exchange(ref _orphansCleaned, 1) == 1)
        {
            return;
        }

        var limit = _clock.GetUtcNow().UtcDateTime.AddHours(-1);
        foreach (var file in Directory.EnumerateFiles(_directory, "*.tmp").Where(f => File.GetLastWriteTimeUtc(f) < limit))
        {
            TryDelete(file);
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not delete temporary file {Path}", path);
        }
    }

    private void OnChanged(Guid userId)
    {
        try
        {
            RatingsChanged?.Invoke(this, new RatingsChangedEventArgs(userId));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "A RatingsChanged handler failed");
        }
    }

    private sealed class UserRatings
    {
        public object Gate { get; } = new();

        public Dictionary<Guid, RatingEntry> Ratings { get; } = new();

        public string? ReadOnlyReason { get; set; }

        public UserPreferences Preferences { get; set; } = new();

        public Action Snapshot()
        {
            var ratings = new Dictionary<Guid, RatingEntry>(Ratings);
            var preferences = Preferences;
            return () =>
            {
                Ratings.Clear();
                foreach (var pair in ratings)
                {
                    Ratings[pair.Key] = pair.Value;
                }

                Preferences = preferences;
            };
        }
    }

    private sealed class RatingFile
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("userId")]
        public Guid UserId { get; set; }

        [JsonPropertyName("ratings")]
        public List<RatingEntry>? Ratings { get; set; }

        [JsonPropertyName("preferences")]
        public UserPreferences? Preferences { get; set; }
    }
}
