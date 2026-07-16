namespace DeepSeekSpendWidget.Probe.Probe;

internal static class DeepSeekHostPolicy
{
    private static readonly HashSet<string> IdentityCollectionSegments = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "accounts",
        "users",
        "members",
        "organizations",
        "organisations",
        "orgs",
        "teams",
        "projects",
        "workspaces",
        "tenants",
    };

    private static readonly HashSet<string> StaticIdentityRouteSegments = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "balance",
        "balances",
        "usage",
        "quota",
        "billing",
        "costs",
        "spend",
        "tokens",
        "current",
        "me",
        "profile",
        "today",
        "month",
        "history",
        "stats",
        "summary",
        "settings",
        "status",
        "search",
        "list",
        "count",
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
            var followsIdentityCollection = index > 0
                && IsIdentityCollectionSegment(segments[index - 1]);
            segments[index] = followsIdentityCollection
                && segments[index].Length > 0
                && !IsStaticIdentityRouteSegment(segments[index])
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
                && segment.All(IsCommonTokenCharacter)))
            return "{id}";
        return segment;
    }

    internal static bool IsIdentityCollectionSegment(string segment)
    {
        return IdentityCollectionSegments.Contains(segment);
    }

    internal static bool IsStaticIdentityRouteSegment(string segment)
    {
        return StaticIdentityRouteSegments.Contains(segment);
    }

    private static bool IsCommonTokenCharacter(char character)
    {
        return char.IsLetterOrDigit(character)
            || character is '-' or '_' or '.' or '+' or '=' or '%';
    }
}
