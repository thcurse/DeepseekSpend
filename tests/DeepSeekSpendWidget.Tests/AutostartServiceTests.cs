using DeepSeekSpendWidget.Services;

namespace DeepSeekSpendWidget.Tests;

public sealed class AutostartServiceTests
{
    private const string ExecutablePath = @"C:\path with space\app.exe";
    private const string ExpectedCommand = "\"C:\\path with space\\app.exe\"";

    [Fact]
    public void Enable_writes_quoted_current_executable_command()
    {
        var registry = new FakeAutostartRegistry();
        var service = new AutostartService(ExecutablePath, registry);

        service.Enable();

        Assert.Equal(AutostartService.ValueName, registry.LastSetName);
        Assert.Equal(ExpectedCommand, registry.Value);
        Assert.True(service.IsEnabled());
    }

    [Fact]
    public void Disable_deletes_run_value()
    {
        var registry = new FakeAutostartRegistry { Value = ExpectedCommand };
        var service = new AutostartService(ExecutablePath, registry);

        service.Disable();

        Assert.Equal(AutostartService.ValueName, registry.LastDeletedName);
        Assert.Null(registry.Value);
        Assert.False(service.IsEnabled());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("C:\\path with space\\app.exe", false)]
    [InlineData("\"C:\\other\\app.exe\"", false)]
    [InlineData(ExpectedCommand, true)]
    public void IsEnabled_requires_exact_current_executable_command(
        string? storedCommand,
        bool expected)
    {
        var registry = new FakeAutostartRegistry { Value = storedCommand };
        var service = new AutostartService(ExecutablePath, registry);

        Assert.Equal(expected, service.IsEnabled());
    }

    [Fact]
    public void Enable_and_disable_are_idempotent()
    {
        var registry = new FakeAutostartRegistry();
        var service = new AutostartService(ExecutablePath, registry);

        service.Enable();
        service.Enable();
        service.Disable();
        service.Disable();

        Assert.Equal(1, registry.SetCount);
        Assert.Equal(1, registry.DeleteCount);
    }

    private sealed class FakeAutostartRegistry : IAutostartRegistry
    {
        internal string? Value { get; set; }

        internal string? LastSetName { get; private set; }

        internal string? LastDeletedName { get; private set; }

        internal int SetCount { get; private set; }

        internal int DeleteCount { get; private set; }

        public string? GetValue(string name) => Value;

        public void SetValue(string name, string value)
        {
            LastSetName = name;
            if (string.Equals(Value, value, StringComparison.Ordinal))
                return;

            Value = value;
            SetCount++;
        }

        public void DeleteValue(string name)
        {
            LastDeletedName = name;
            if (Value is null)
                return;

            Value = null;
            DeleteCount++;
        }
    }
}
