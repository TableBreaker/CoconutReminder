using CoconutReminder.Models;

namespace CoconutReminder.Services;

public sealed class RepoStore
{
    public const int MaxKeyLength = 64;
    public const int MaxDisplayNameLength = 48;

    private readonly PersistenceService _persistence;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _sync = new();
    private readonly List<RepoDefinition> _repos = new();

    public event Action? ReposChanged;

    public RepoStore(PersistenceService persistence, Func<DateTimeOffset>? utcNow = null)
    {
        _persistence = persistence;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public static bool TryNormalizeRepoKey(string? rawKey, out string normalizedKey, out string error)
    {
        normalizedKey = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(rawKey))
        {
            error = L.Get("Str_Error_RepoKeyEmpty");
            return false;
        }

        var trimmed = rawKey.Trim().ToLowerInvariant();
        if (trimmed is "all")
        {
            error = L.Get("Str_Error_RepoKeyReserved");
            return false;
        }

        if (trimmed.Length > MaxKeyLength)
        {
            error = L.Format("Str_Error_KeyTooLong", MaxKeyLength);
            return false;
        }

        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '?' or '#' or '&' or '%')
            {
                error = L.Get("Str_Error_RepoKeyInvalidChars");
                return false;
            }
        }

        normalizedKey = trimmed;
        return true;
    }

    public static List<string> ParseAliasesText(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return new List<string>();
        }

        var parts = rawText.Split([',', '，', ';', '；', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return NormalizeAliases(parts);
    }

    public static List<string> NormalizeAliases(IEnumerable<string>? rawAliases)
    {
        var result = new List<string>();
        if (rawAliases is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in rawAliases)
        {
            if (string.IsNullOrWhiteSpace(item))
            {
                continue;
            }

            var cleaned = item.Trim().Trim('"', '\'').Trim();
            if (string.IsNullOrEmpty(cleaned))
            {
                continue;
            }

            var dedupKey = RepoNormalizer.NormalizePathLike(cleaned);
            if (string.IsNullOrEmpty(dedupKey))
            {
                continue;
            }

            if (seen.Add(dedupKey))
            {
                result.Add(cleaned);
            }
        }

        return result;
    }

    public void LoadFromDisk()
    {
        var loaded = _persistence.LoadReposIfExists();
        lock (_sync)
        {
            _repos.Clear();

            if (loaded is null)
            {
                // First run: initialize with an empty list (never seed business-specific repos)
                PersistLocked();
            }
            else
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in loaded.Repos)
                {
                    if (item is null)
                    {
                        continue;
                    }

                    if (!TryNormalizeRepoKey(item.Key, out var key, out _) || !seen.Add(key))
                    {
                        continue;
                    }

                    var colorHex = TagColorHelper.TryNormalizeHex(item.Color, out var normalizedHex, out _)
                        ? normalizedHex
                        : RepoPalette.PickDeterministicPoolHex(key);

                    var displayName = NormalizeDisplayName(item.DisplayName, key);
                    var aliases = NormalizeAliases(item.Aliases);

                    _repos.Add(new RepoDefinition
                    {
                        Key = key,
                        DisplayName = displayName,
                        Color = colorHex,
                        Aliases = aliases,
                        Pinned = item.Pinned
                    });
                }
            }
        }

        ReposChanged?.Invoke();
    }

    public List<RepoDefinition> GetRepos()
    {
        lock (_sync)
        {
            return _repos.Select(r => r.Clone()).ToList();
        }
    }

    public List<RepoDefinition> GetPinnedRepos()
    {
        lock (_sync)
        {
            return _repos.Where(r => r.Pinned).Select(r => r.Clone()).ToList();
        }
    }

    public RepoDefinition? GetByKey(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return null;
        }

        var trimmed = rawKey.Trim().ToLowerInvariant();
        lock (_sync)
        {
            return _repos.FirstOrDefault(r => string.Equals(r.Key, trimmed, StringComparison.OrdinalIgnoreCase))?.Clone();
        }
    }

    public string NormalizeRepo(string? raw)
    {
        List<RepoDefinition> snapshot;
        lock (_sync)
        {
            snapshot = _repos.Count == 0 ? new List<RepoDefinition>() : _repos.Select(r => r.Clone()).ToList();
        }

        return RepoNormalizer.Normalize(raw, snapshot);
    }

    public RepoTheme ResolveTheme(string? repo)
    {
        List<RepoDefinition> snapshot;
        lock (_sync)
        {
            snapshot = _repos.Count == 0 ? new List<RepoDefinition>() : _repos.Select(r => r.Clone()).ToList();
        }

        return RepoPalette.GetTheme(repo, snapshot);
    }

    public RepoDefinition UpsertRepo(UpsertRepoRequest request)
    {
        var validated = ValidateAndBuild(request);

        RepoDefinition snapshot;
        lock (_sync)
        {
            var idx = _repos.FindIndex(r => string.Equals(r.Key, validated.Key, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _repos[idx] = validated;
            }
            else
            {
                _repos.Add(validated);
            }

            snapshot = validated.Clone();
            PersistLocked();
        }

        ReposChanged?.Invoke();
        return snapshot;
    }

    public List<RepoDefinition> ReplaceAllRepos(IEnumerable<UpsertRepoRequest> requests)
    {
        if (requests is null)
        {
            throw new ArgumentException("Field 'repos' is required.", nameof(requests));
        }

        var nextList = new List<RepoDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var req in requests)
        {
            if (req is null)
            {
                throw new ArgumentException("Repo item cannot be null.", nameof(requests));
            }

            var validated = ValidateAndBuild(req);
            if (!seen.Add(validated.Key))
            {
                throw new ArgumentException($"Duplicate repo key: {validated.Key}", nameof(requests));
            }

            nextList.Add(validated);
        }

        List<RepoDefinition> snapshot;
        lock (_sync)
        {
            _repos.Clear();
            _repos.AddRange(nextList);
            PersistLocked();
            snapshot = _repos.Select(r => r.Clone()).ToList();
        }

        ReposChanged?.Invoke();
        return snapshot;
    }

    public bool DeleteRepo(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return false;
        }

        var normalized = rawKey.Trim().ToLowerInvariant();
        bool removed;
        lock (_sync)
        {
            removed = _repos.RemoveAll(r => string.Equals(r.Key, normalized, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                PersistLocked();
            }
        }

        if (removed)
        {
            ReposChanged?.Invoke();
        }

        return removed;
    }

    private static RepoDefinition ValidateAndBuild(UpsertRepoRequest request)
    {
        if (!TryNormalizeRepoKey(request.Key, out var key, out var keyError))
        {
            throw new ArgumentException(keyError, nameof(request));
        }

        if (!TagColorHelper.TryNormalizeHex(request.Color, out var colorHex, out _))
        {
            throw new ArgumentException(L.Get("Str_Error_InvalidHexValue"), nameof(request));
        }

        var displayName = NormalizeDisplayName(request.DisplayName, key);
        var aliases = NormalizeAliases(request.Aliases);

        return new RepoDefinition
        {
            Key = key,
            DisplayName = displayName,
            Color = colorHex,
            Aliases = aliases,
            Pinned = request.Pinned
        };
    }

    private static string NormalizeDisplayName(string? rawDisplayName, string fallbackKey)
    {
        var trimmed = (rawDisplayName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return fallbackKey;
        }

        return trimmed.Length > MaxDisplayNameLength ? trimmed[..MaxDisplayNameLength] : trimmed;
    }

    private void PersistLocked()
    {
        var doc = new RepoStorageDocument
        {
            SchemaVersion = 1,
            SavedAt = _utcNow(),
            Repos = _repos.Select(r => r.Clone()).ToList()
        };
        _persistence.SaveRepos(doc);
    }
}
