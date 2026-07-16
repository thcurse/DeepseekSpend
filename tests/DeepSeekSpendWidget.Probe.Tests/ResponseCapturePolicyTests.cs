using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class ResponseCapturePolicyTests
{
    [Theory]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "application/json", true)]
    [InlineData("https://platform.deepseek.com/api/usage", 401, "application/json", false)]
    [InlineData("https://platform.deepseek.com/index.html", 200, "text/html", false)]
    [InlineData("https://example.org/api/usage", 200, "application/json", false)]
    public void ShouldReadBody_filters_before_content_access(string uri, int status, string contentType, bool expected)
    {
        Assert.Equal(expected, ResponseCapturePolicy.ShouldReadBody(new Uri(uri), status, contentType));
    }
}
