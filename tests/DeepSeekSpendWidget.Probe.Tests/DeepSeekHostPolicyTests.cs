using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class DeepSeekHostPolicyTests
{
    [Theory]
    [InlineData("https://platform.deepseek.com/usage", true)]
    [InlineData("https://api.deepseek.com/user/balance", true)]
    [InlineData("https://deepseek.com/", true)]
    [InlineData("http://platform.deepseek.com/usage", false)]
    [InlineData("https://deepseek.com.example.org/usage", false)]
    [InlineData("https://example.org/", false)]
    public void IsAllowed_requires_https_and_deepseek_domain(string value, bool expected)
    {
        Assert.Equal(expected, DeepSeekHostPolicy.IsAllowed(new Uri(value)));
    }

    [Fact]
    public void IsAllowed_rejects_userinfo()
    {
        var uri = new Uri("https://alice:secret@platform.deepseek.com/api/usage");

        Assert.False(DeepSeekHostPolicy.IsAllowed(uri));
    }

    [Fact]
    public void ToSafeEndpoint_rejects_userinfo_without_exposing_credentials()
    {
        var uri = new Uri("https://alice:secret@platform.deepseek.com/api/usage");

        Assert.Throws<ArgumentException>(() => DeepSeekHostPolicy.ToSafeEndpoint(uri));
    }

    [Fact]
    public void ToSafeEndpoint_removes_query_and_fragment()
    {
        var uri = new Uri("https://platform.deepseek.com/api/usage?account=secret#section");
        Assert.Equal(
            "https://platform.deepseek.com/api/usage",
            DeepSeekHostPolicy.ToSafeEndpoint(uri));
    }

    [Fact]
    public void ToSafeEndpoint_redacts_identifier_path_segments()
    {
        var uri = new Uri(
            "https://platform.deepseek.com/api/accounts/3f14a950-72e6-4d32-a202-2d20f0c13f66/usage");
        Assert.Equal(
            "https://platform.deepseek.com/api/accounts/{id}/usage",
            DeepSeekHostPolicy.ToSafeEndpoint(uri));
    }

    [Theory]
    [InlineData("alice%40example.com")]
    [InlineData("12345")]
    [InlineData("0123456789abcdef")]
    public void ToSafeEndpoint_redacts_additional_sensitive_path_segments(string segment)
    {
        var uri = new Uri($"https://platform.deepseek.com/api/accounts/{segment}/usage");

        Assert.Equal(
            "https://platform.deepseek.com/api/accounts/{id}/usage",
            DeepSeekHostPolicy.ToSafeEndpoint(uri));
    }

    [Theory]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.abc.signature")]
    [InlineData("abcdefghijklmnopqrstuv==")]
    [InlineData("abc%2Bdef%2Fghi%3D0123456789")]
    [InlineData("abcdefghijklmnopqrstuv")]
    public void SanitizeIdentifier_redacts_common_long_token_formats(string segment)
    {
        Assert.Equal("{id}", DeepSeekHostPolicy.SanitizeIdentifier(segment));
    }

    [Theory]
    [InlineData("/api/accounts/alice@example.com/usage", "/api/accounts/{id}/usage")]
    [InlineData("/api/accounts/alice/usage", "/api/accounts/{id}/usage")]
    [InlineData("/api/users/bob/usage", "/api/users/{id}/usage")]
    [InlineData("/api/Users/Casey/usage", "/api/Users/{id}/usage")]
    public void ToSafeEndpoint_redacts_segments_after_identity_resources(
        string path,
        string expectedPath)
    {
        var uri = new Uri("https://platform.deepseek.com" + path);

        Assert.Equal(
            "https://platform.deepseek.com" + expectedPath,
            DeepSeekHostPolicy.ToSafeEndpoint(uri));
    }

    [Fact]
    public void ToSafeEndpoint_preserves_static_route_segments()
    {
        var uri = new Uri("https://platform.deepseek.com/api/usage/today");

        Assert.Equal(
            "https://platform.deepseek.com/api/usage/today",
            DeepSeekHostPolicy.ToSafeEndpoint(uri));
    }

    [Theory]
    [InlineData("https://api.deepseek.com/user/balance")]
    [InlineData("https://platform.deepseek.com/account/usage")]
    [InlineData("https://platform.deepseek.com/accounts/")]
    [InlineData("https://platform.deepseek.com/accounts/usage")]
    [InlineData("https://platform.deepseek.com/accounts/Usage")]
    public void ToSafeEndpoint_preserves_static_and_empty_identity_routes(string value)
    {
        var uri = new Uri(value);

        Assert.Equal(value, DeepSeekHostPolicy.ToSafeEndpoint(uri));
    }
}
