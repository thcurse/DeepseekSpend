using System.IO;
using Microsoft.Win32;

namespace DeepSeekSpendWidget.Services;

internal interface IAutostartRegistry
{
    string? GetValue(string name);

    void SetValue(string name, string value);

    void DeleteValue(string name);
}

internal sealed class AutostartService
{
    internal const string ValueName = "DeepSeekSpendWidget";

    private readonly string _command;
    private readonly IAutostartRegistry _registry;

    internal AutostartService(
        string executablePath,
        IAutostartRegistry? registry = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        var fullPath = Path.GetFullPath(executablePath);
        _command = $"\"{fullPath}\"";
        _registry = registry ?? new CurrentUserRunRegistry();
    }

    internal bool IsEnabled() => string.Equals(
        _registry.GetValue(ValueName),
        _command,
        StringComparison.Ordinal);

    internal void Enable()
    {
        if (!IsEnabled())
            _registry.SetValue(ValueName, _command);
    }

    internal void Disable()
    {
        if (_registry.GetValue(ValueName) is not null)
            _registry.DeleteValue(ValueName);
    }

    private sealed class CurrentUserRunRegistry : IAutostartRegistry
    {
        private const string RunKeyPath =
            @"Software\Microsoft\Windows\CurrentVersion\Run";

        public string? GetValue(string name)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                as string;
        }

        public void SetValue(string name, string value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            key.SetValue(name, value, RegistryValueKind.String);
        }

        public void DeleteValue(string name)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
    }
}
