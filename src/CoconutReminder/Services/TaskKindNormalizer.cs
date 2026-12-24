namespace CoconutReminder.Services;

public static class TaskKindNormalizer
{
    public const string General = "general";

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return General;
        }

        var normalized = raw.Trim().ToLowerInvariant();
        return normalized is "normal" or "default" ? General : normalized;
    }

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
