using System.IO;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class WebViewProfilePaths
{
    internal static string GetUserDataFolder(string localApplicationData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localApplicationData);
        return Path.Combine(localApplicationData, "DeepSeekSpendWidget", "Probe", "WebView2");
    }

    internal static string GetCurrentUserDataFolder()
    {
        return GetUserDataFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }
}
