using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace DeepSeekSpendWidget.Probe.Probe;

internal sealed class WebView2NetworkObserver : IDisposable
{
    private readonly CoreWebView2 _webView;
    private readonly CaptureSessionGate _captureGate = new();
    private bool _disposed;

    internal WebView2NetworkObserver(CoreWebView2 webView)
    {
        _webView = webView;
        _webView.WebResourceResponseReceived += OnResponseReceived;
    }

    internal event EventHandler<ResponseCandidate>? CandidateCaptured;

    internal void Start()
    {
        _captureGate.Start();
    }

    internal void Stop()
    {
        _captureGate.Stop();
    }

    private async void OnResponseReceived(
        object? sender,
        CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (!_captureGate.TryGetTicket(out var ticket))
            return;

        ResponseCandidate candidate;
        try
        {
            var request = args.Request;
            var response = args.Response;
            if (!Uri.TryCreate(request.Uri, UriKind.Absolute, out var uri))
                return;

            var method = request.Method;
            var statusCode = response.StatusCode;
            var contentType = TryGetHeader(response.Headers, "Content-Type");
            if (!ResponseCapturePolicy.ShouldReadBody(uri, statusCode, contentType))
                return;

            var source = await response.GetContentAsync();
            if (source is null)
                return;

            await using (source)
            {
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
                candidate = new ResponseCandidate(
                    Guid.NewGuid(),
                    method,
                    DeepSeekHostPolicy.ToSafeEndpoint(uri),
                    statusCode,
                    contentType ?? "application/json",
                    DateTimeOffset.UtcNow,
                    projection);
            }
        }
        catch (JsonException)
        {
            // A response labelled as JSON may still contain invalid JSON; ignore it.
            return;
        }
        catch (COMException)
        {
            // Navigation can invalidate transient WebView response objects; ignore this response.
            return;
        }
        catch (ObjectDisposedException)
        {
            // Navigation can dispose the response stream; a later refresh can capture it.
            return;
        }
        catch (IOException)
        {
            // Navigation can destroy the response stream; a later refresh can capture it.
            return;
        }

        if (!_captureGate.CanPublish(ticket))
            return;

        CandidateCaptured?.Invoke(this, candidate);
    }

    private static string? TryGetHeader(
        CoreWebView2HttpResponseHeaders headers,
        string name)
    {
        return headers.Contains(name) ? headers.GetHeader(name) : null;
    }

    public void Dispose()
    {
        _captureGate.Dispose();
        if (_disposed)
            return;

        _webView.WebResourceResponseReceived -= OnResponseReceived;
        _disposed = true;
    }
}

internal readonly record struct CaptureTicket(long Generation);

internal sealed class CaptureSessionGate : IDisposable
{
    private readonly object _sync = new();
    private long _generation;
    private bool _capturing;
    private bool _disposed;

    internal void Start()
    {
        lock (_sync)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(CaptureSessionGate));
            if (_capturing)
                return;

            _generation++;
            _capturing = true;
        }
    }

    internal void Stop()
    {
        lock (_sync)
        {
            _capturing = false;
        }
    }

    internal bool TryGetTicket(out CaptureTicket ticket)
    {
        lock (_sync)
        {
            if (_disposed || !_capturing)
            {
                ticket = default;
                return false;
            }

            ticket = new CaptureTicket(_generation);
            return true;
        }
    }

    internal bool CanPublish(CaptureTicket ticket)
    {
        lock (_sync)
        {
            return !_disposed
                && _capturing
                && ticket.Generation == _generation;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _capturing = false;
            _disposed = true;
        }
    }
}
