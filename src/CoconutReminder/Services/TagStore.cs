using CoconutReminder.Models;

namespace CoconutReminder.Services;

public sealed class TagStore
{
    public const int MaxKeyLength = 48;
    public const int MaxLabelLength = 32;

    private static readonly TagDefinition DefaultMrMergeTag = new()
    {
        Key = TaskKindNormalizer.MrMerge,
        Label = "MR",
        Color = "#C97E6D",
        HighlightRing = true
    };

    private readonly PersistenceService _persistence;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _sync = new();
    private readonly List<TagDefinition> _tags = new();

    public event Action? TagsChanged;

    public TagStore(PersistenceService persistence, Func<DateTimeOffset>? utcNow = null)
    {
        _persistence = persistence;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public static bool TryNormalizeTagKey(string? rawKey, out string normalizedKey, out string error)
    {
        normalizedKey = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(rawKey))
        {
            error = "标签标识 key 不能为空";
            return false;
        }

        var trimmed = rawKey.Trim().ToLowerInvariant();
        if (trimmed is "general" or "normal" or "default")
        {
            error = "key 不能使用保留字 general / normal / default";
            return false;
        }

        var canonical = TaskKindNormalizer.Normalize(trimmed);
        if (canonical == TaskKindNormalizer.General)
        {
            error = "key 不能使用保留字 general / normal / default";
            return false;
        }

        if (canonical.Length > MaxKeyLength)
        {
            error = $"key 长度不能超过 {MaxKeyLength} 个字符";
            return false;
        }

        foreach (char c in canonical)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '?' or '#' or '&' or '%')
            {
                error = "key 不能包含空白或 URL 特殊字符（/ \\ ? # & %）";
                return false;
            }
        }

        normalizedKey = canonical;
        return true;
    }

    public void LoadFromDisk()
    {
        var loaded = _persistence.LoadTagsIfExists();
        lock (_sync)
        {
            _tags.Clear();

            if (loaded is null)
            {
                _tags.Add(DefaultMrMergeTag.Clone());
                PersistLocked();
            }
            else
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in loaded.Tags)
                {
                    if (item is null)
                    {
                        continue;
                    }

                    if (!TryNormalizeTagKey(item.Key, out var key, out _) || !seen.Add(key))
                    {
                        continue;
                    }

                    var colorHex = TagColorHelper.TryNormalizeHex(item.Color, out var normalizedHex, out _)
                        ? normalizedHex
                        : TagColorHelper.FallbackAccentHex;

                    var label = NormalizeLabel(item.Label, key);
                    _tags.Add(new TagDefinition
                    {
                        Key = key,
                        Label = label,
                        Color = colorHex,
                        HighlightRing = item.HighlightRing
                    });
                }
            }
        }

        TagsChanged?.Invoke();
    }

    public List<TagDefinition> GetTags()
    {
        lock (_sync)
        {
            return _tags.Select(t => t.Clone()).ToList();
        }
    }

    public TagDefinition? GetByKey(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return null;
        }

        var normalized = TaskKindNormalizer.Normalize(rawKey);
        if (normalized == TaskKindNormalizer.General)
        {
            return null;
        }

        lock (_sync)
        {
            return _tags.FirstOrDefault(t => string.Equals(t.Key, normalized, StringComparison.OrdinalIgnoreCase))?.Clone();
        }
    }

    public TagDefinition UpsertTag(UpsertTagRequest request)
    {
        var validated = ValidateAndBuild(request);

        TagDefinition snapshot;
        lock (_sync)
        {
            var idx = _tags.FindIndex(t => string.Equals(t.Key, validated.Key, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _tags[idx] = validated;
            }
            else
            {
                _tags.Add(validated);
            }

            snapshot = validated.Clone();
            PersistLocked();
        }

        TagsChanged?.Invoke();
        return snapshot;
    }

    public List<TagDefinition> ReplaceAllTags(IEnumerable<UpsertTagRequest> requests)
    {
        if (requests is null)
        {
            throw new ArgumentException("Field 'tags' is required.", nameof(requests));
        }

        var nextList = new List<TagDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var req in requests)
        {
            if (req is null)
            {
                throw new ArgumentException("Tag item cannot be null.", nameof(requests));
            }

            var validated = ValidateAndBuild(req);
            if (!seen.Add(validated.Key))
            {
                throw new ArgumentException($"Duplicate tag key: {validated.Key}", nameof(requests));
            }

            nextList.Add(validated);
        }

        List<TagDefinition> snapshot;
        lock (_sync)
        {
            _tags.Clear();
            _tags.AddRange(nextList);
            PersistLocked();
            snapshot = _tags.Select(t => t.Clone()).ToList();
        }

        TagsChanged?.Invoke();
        return snapshot;
    }

    public bool DeleteTag(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return false;
        }

        var normalized = TaskKindNormalizer.Normalize(rawKey);
        if (normalized == TaskKindNormalizer.General)
        {
            return false;
        }

        bool removed;
        lock (_sync)
        {
            removed = _tags.RemoveAll(t => string.Equals(t.Key, normalized, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                PersistLocked();
            }
        }

        if (removed)
        {
            TagsChanged?.Invoke();
        }

        return removed;
    }

    public TagVisualStyle? ResolveVisualStyle(string? rawKind)
    {
        var normalized = TaskKindNormalizer.Normalize(rawKind);
        if (string.Equals(normalized, TaskKindNormalizer.General, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        TagDefinition? matched;
        lock (_sync)
        {
            matched = _tags.FirstOrDefault(t => string.Equals(t.Key, normalized, StringComparison.OrdinalIgnoreCase));
        }

        if (matched is not null)
        {
            return TagColorHelper.DeriveVisualStyle(
                matched.Key,
                matched.Label,
                matched.Color,
                matched.HighlightRing,
                isFallback: false);
        }

        return TagColorHelper.DeriveVisualStyle(
            normalized,
            normalized,
            TagColorHelper.FallbackAccentHex,
            highlightRing: false,
            isFallback: true);
    }

    private static TagDefinition ValidateAndBuild(UpsertTagRequest request)
    {
        if (!TryNormalizeTagKey(request.Key, out var key, out var keyError))
        {
            throw new ArgumentException(keyError, nameof(request));
        }

        if (!TagColorHelper.TryNormalizeHex(request.Color, out var colorHex, out _))
        {
            throw new ArgumentException("颜色必须是合法的 #RGB 或 #RRGGBB Hex 值", nameof(request));
        }

        var label = NormalizeLabel(request.Label, key);

        return new TagDefinition
        {
            Key = key,
            Label = label,
            Color = colorHex,
            HighlightRing = request.HighlightRing
        };
    }

    private static string NormalizeLabel(string? rawLabel, string fallbackKey)
    {
        var trimmed = (rawLabel ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return fallbackKey;
        }

        return trimmed.Length > MaxLabelLength ? trimmed[..MaxLabelLength] : trimmed;
    }

    private void PersistLocked()
    {
        var doc = new TagStorageDocument
        {
            SchemaVersion = 1,
            SavedAt = _utcNow(),
            Tags = _tags.Select(t => t.Clone()).ToList()
        };
        _persistence.SaveTags(doc);
    }
}
