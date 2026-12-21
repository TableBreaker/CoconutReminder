namespace CoconutReminder.Services;

public static class TaskKindNormalizer
{
    public const string General = "general";
    public const string MrMerge = "mr_merge";

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return General;
        }

        var normalized = raw.Trim().ToLowerInvariant();
        return normalized switch
        {
            "mr" or "merge_mr" or "merge-mr" or "mr-merge" or "mr_merge" => MrMerge,
            "general" or "normal" or "default" => General,
            _ => normalized
        };
    }

    public static bool IsMrMerge(string? kind) =>
        string.Equals(Normalize(kind), MrMerge, StringComparison.OrdinalIgnoreCase);

    public static bool TryGetSafeHttpUrl(string? raw, out string safeUrl)
    {
        safeUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            safeUrl = uri.AbsoluteUri;
            return true;
        }

        return false;
    }
}
