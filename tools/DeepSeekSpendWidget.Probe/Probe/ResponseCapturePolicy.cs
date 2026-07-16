using System.Net.Http.Headers;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class ResponseCapturePolicy
{
    internal const int MaxBodyBytes = 2_000_000;

    internal static bool ShouldReadBody(Uri uri, int statusCode, string? contentType)
    {
        if (!DeepSeekHostPolicy.IsAllowed(uri)
            || statusCode is < 200 or >= 300
            || !MediaTypeHeaderValue.TryParse(contentType, out var parsedContentType))
        {
            return false;
        }

        var mediaType = parsedContentType.MediaType;
        if (string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        const string applicationPrefix = "application/";
        const string jsonSuffix = "+json";

        return mediaType is not null
            && mediaType.StartsWith(applicationPrefix, StringComparison.OrdinalIgnoreCase)
            && mediaType.Length > applicationPrefix.Length + jsonSuffix.Length
            && mediaType.EndsWith(jsonSuffix, StringComparison.OrdinalIgnoreCase);
    }
}
