namespace DeepSeekSpendWidget.Probe.Probe;

internal static class DeepSeekHostPolicy
{
    private static readonly HashSet<string> IdentityResourceSegments = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "accounts",
        "account",
        "users",
        "user",
        "members",
        "member",
        "organizations",
        "organization",
        "organisations",
        "organisation",
        "orgs",
        "teams",
        "team",
        "projects",
        "project",
        "workspaces",
        "workspace",
        "tenants",
        "tenant",
    };

    internal static bool IsAllowed(Uri uri)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return false;

        return string.Equals(uri.Host, "deepseek.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".deepseek.com", StringComparison.OrdinalIgnoreCase);
    }

    internal static string ToSafeEndpoint(Uri uri)
    {
        if (!IsAllowed(uri))
            throw new ArgumentException("Only HTTPS DeepSeek endpoints are allowed.", nameof(uri));

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.None);
        for (var index = 0; index < segments.Length; index++)
        {
            segments[index] = index > 0
                && IdentityResourceSegments.Contains(segments[index - 1])
                ? "{id}"
                : SanitizeIdentifier(segments[index]);
        }

        return uri.GetLeftPart(UriPartial.Authority) + string.Join('/', segments);
    }

    internal static string SanitizeIdentifier(string segment)
    {
        if (Guid.TryParse(segment, out _)
            || (segment.Length > 0 && segment.All(char.IsDigit))
            || (segment.Length >= 16 && segment.All(Uri.IsHexDigit))
            || (segment.Contains('%') && Uri.UnescapeDataString(segment).Contains('@'))
            || (segment.Length >= 20
                && segment.All(character => char.IsLetterOrDigit(character)
                    || character is '-' or '_')))
            return "{id}";
        return segment;
    }
}
