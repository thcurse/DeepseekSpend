using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class WebViewProfilePathsTests
{
    [Fact]
    public void GetUserDataFolder_stays_under_supplied_local_app_data()
    {
        var result = WebViewProfilePaths.GetUserDataFolder(@"C:\Users\tester\AppData\Local");

        Assert.Equal(@"C:\Users\tester\AppData\Local\DeepSeekSpendWidget\Probe\WebView2", result);
    }
}
