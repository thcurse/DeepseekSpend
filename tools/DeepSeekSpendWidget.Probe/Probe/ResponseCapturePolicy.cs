namespace DeepSeekSpendWidget.Probe.Probe;

internal static class ResponseCapturePolicy
{
    internal const int MaxBodyBytes = 2_000_000;

    internal static bool ShouldReadBody(Uri uri, int statusCode, string? contentType)
    {
        return DeepSeekHostPolicy.IsAllowed(uri)
            && statusCode is >= 200 and < 300
            && contentType is not null
            && (contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase)
                || contentType.Contains("+json", StringComparison.OrdinalIgnoreCase));
    }
}
