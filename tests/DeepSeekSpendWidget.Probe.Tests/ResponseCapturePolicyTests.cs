using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class ResponseCapturePolicyTests
{
    [Theory]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "application/json", true)]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "application/json; charset=utf-8", true)]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "APPLICATION/JSON; CHARSET=UTF-8", true)]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "application/problem+json; charset=utf-8", true)]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "application/jsonp", false)]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "text/plain; note=application/json", false)]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "application/x+json-notreally", false)]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "text/problem+json", false)]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "", false)]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "   ", false)]
    [InlineData("https://platform.deepseek.com/api/usage", 199, "application/json", false)]
    [InlineData("https://platform.deepseek.com/api/usage", 299, "application/json", true)]
    [InlineData("https://platform.deepseek.com/api/usage", 300, "application/json", false)]
    [InlineData("https://platform.deepseek.com/api/usage", 401, "application/json", false)]
    [InlineData("https://platform.deepseek.com/index.html", 200, "text/html", false)]
    [InlineData("https://example.org/api/usage", 200, "application/json", false)]
    public void ShouldReadBody_filters_before_content_access(string uri, int status, string contentType, bool expected)
    {
        Assert.Equal(expected, ResponseCapturePolicy.ShouldReadBody(new Uri(uri), status, contentType));
    }

    [Fact]
    public void ShouldReadBody_rejects_null_content_type()
    {
        var uri = new Uri("https://platform.deepseek.com/api/usage");

        Assert.False(ResponseCapturePolicy.ShouldReadBody(uri, 200, null));
    }
}
