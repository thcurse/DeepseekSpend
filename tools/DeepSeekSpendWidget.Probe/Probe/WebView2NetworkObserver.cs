using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace DeepSeekSpendWidget.Probe.Probe;

internal sealed class WebView2NetworkObserver : IDisposable
{
    private readonly CoreWebView2 _webView;
    private bool _capturing;
    private bool _disposed;

    internal WebView2NetworkObserver(CoreWebView2 webView)
    {
        _webView = webView;
        _webView.WebResourceResponseReceived += OnResponseReceived;
    }

    internal event EventHandler<ResponseCandidate>? CandidateCaptured;

    internal void Start()
    {
        _capturing = true;
    }

    internal void Stop()
    {
        _capturing = false;
    }

    private async void OnResponseReceived(
        object? sender,
        CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (!_capturing
            || !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri))
        {
            return;
        }

        var contentType = TryGetHeader(args.Response.Headers, "Content-Type");
        if (!ResponseCapturePolicy.ShouldReadBody(
                uri,
                args.Response.StatusCode,
                contentType))
        {
            return;
        }

        try
        {
            await using var source = await args.Response.GetContentAsync();
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];

            while (true)
            {
                var read = await source.ReadAsync(chunk);
                if (read == 0)
                    break;
                if (buffer.Length + read > ResponseCapturePolicy.MaxBodyBytes)
                    return;

                await buffer.WriteAsync(chunk.AsMemory(0, read));
            }

            buffer.Position = 0;
            using var document = await JsonDocument.ParseAsync(buffer);
            var projection = JsonShapeProjector.Project(document.RootElement);
            var candidate = new ResponseCandidate(
                Guid.NewGuid(),
                args.Request.Method,
                DeepSeekHostPolicy.ToSafeEndpoint(uri),
                args.Response.StatusCode,
                contentType ?? "application/json",
                DateTimeOffset.UtcNow,
                projection);

            CandidateCaptured?.Invoke(this, candidate);
        }
        catch (JsonException)
        {
            // A response labelled as JSON may still contain invalid JSON; ignore it.
        }
        catch (IOException)
        {
            // Navigation can destroy the response stream; a later refresh can capture it.
        }
    }

    private static string? TryGetHeader(
        CoreWebView2HttpResponseHeaders headers,
        string name)
    {
        return headers.Contains(name) ? headers.GetHeader(name) : null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _webView.WebResourceResponseReceived -= OnResponseReceived;
        _disposed = true;
    }
}
