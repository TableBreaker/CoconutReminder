using CoconutReminder.Models;

namespace CoconutReminder.Services;

public static class RepoNormalizer
{
    public static string Normalize(string? raw, IReadOnlyList<RepoDefinition>? configuredRepos = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "other";
        }

        var trimmed = raw.Trim().Trim('"', '\'').Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return "other";
        }

        bool looksLikePath = LooksLikeFileSystemPath(trimmed);
        var unified = NormalizePathLike(trimmed);
        if (string.IsNullOrWhiteSpace(unified))
        {
            return "other";
        }

        if (configuredRepos is { Count: > 0 })
        {
            // 1. Exact match against configured key or normalized alias (case-insensitive)
            foreach (var repo in configuredRepos)
            {
                if (string.IsNullOrWhiteSpace(repo.Key))
                {
                    continue;
                }

                var repoKey = repo.Key.Trim().ToLowerInvariant();
                if (string.Equals(unified, repoKey, StringComparison.OrdinalIgnoreCase))
                {
                    return repoKey;
                }

                if (repo.Aliases is { Count: > 0 })
                {
                    foreach (var alias in repo.Aliases)
                    {
                        var normAlias = NormalizePathLike(alias);
                        if (!string.IsNullOrEmpty(normAlias) &&
                            string.Equals(unified, normAlias, StringComparison.OrdinalIgnoreCase))
                        {
                            return repoKey;
                        }
                    }
                }
            }

            // 2. Subpath prefix match (longest matching alias wins)
            string? bestPrefixKey = null;
            int bestPrefixLen = -1;
            foreach (var repo in configuredRepos)
            {
                if (string.IsNullOrWhiteSpace(repo.Key) || repo.Aliases is not { Count: > 0 })
                {
                    continue;
                }

                var repoKey = repo.Key.Trim().ToLowerInvariant();
                foreach (var alias in repo.Aliases)
                {
                    var normAlias = NormalizePathLike(alias);
                    if (string.IsNullOrEmpty(normAlias))
                    {
                        continue;
                    }

                    if (unified.Length > normAlias.Length &&
                        unified.StartsWith(normAlias, StringComparison.OrdinalIgnoreCase) &&
                        unified[normAlias.Length] == '\\' &&
                        normAlias.Length > bestPrefixLen)
                    {
                        bestPrefixLen = normAlias.Length;
                        bestPrefixKey = repoKey;
                    }
                }
            }

            if (bestPrefixKey is not null)
            {
                return bestPrefixKey;
            }

            // 3. Path-segment match for non-path aliases (e.g. alias "web-app" matching "D:\work\web-app\src")
            if (looksLikePath)
            {
                var segments = unified.Split('\\', StringSplitOptions.RemoveEmptyEntries);
                for (int s = segments.Length - 1; s >= 0; s--)
                {
                    var segment = segments[s];
                    foreach (var repo in configuredRepos)
                    {
                        if (string.IsNullOrWhiteSpace(repo.Key) || repo.Aliases is not { Count: > 0 })
                        {
                            continue;
                        }

                        var repoKey = repo.Key.Trim().ToLowerInvariant();
                        foreach (var alias in repo.Aliases)
                        {
                            var normAlias = NormalizePathLike(alias);
                            if (string.IsNullOrEmpty(normAlias) || LooksLikeFileSystemPath(normAlias))
                            {
                                continue;
                            }

                            if (string.Equals(segment, normAlias, StringComparison.OrdinalIgnoreCase))
                            {
                                return repoKey;
                            }
                        }
                    }
                }
            }
        }

        // 4. Zero-config fallback:
        //    - If input looks like a filesystem path, extract the leaf directory name
        //    - Otherwise preserve the trimmed short name as-is
        if (looksLikePath)
        {
            var segments = unified.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            for (int i = segments.Length - 1; i >= 0; i--)
            {
                var candidate = segments[i].Trim();
                if (string.IsNullOrEmpty(candidate) || IsDriveToken(candidate))
                {
                    continue;
                }
                return candidate;
            }

            return "other";
        }

        return trimmed;
    }

    public static string NormalizePathLike(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim().Trim('"', '\'').Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return string.Empty;
        }

        return trimmed.Replace('/', '\\').TrimEnd('\\');
    }

    private static bool LooksLikeFileSystemPath(string value)
    {
        if (value.Contains('\\') || value.Contains('/'))
        {
            return true;
        }

        return value.Length >= 2 && char.IsLetter(value[0]) && value[1] == ':';
    }

    private static bool IsDriveToken(string segment) =>
        segment.Length == 2 && char.IsLetter(segment[0]) && segment[1] == ':';
}
