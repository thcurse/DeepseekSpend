using DeepSeekSpendWidget.Models;
using DeepSeekSpendWidget.Storage;
using Microsoft.Data.Sqlite;
using System.Reflection;

namespace DeepSeekSpendWidget.Tests;

public sealed class LocalStoreTests
{
    [Fact]
    public void Constructor_rejects_null_path()
    {
        Assert.Throws<ArgumentNullException>(() => new LocalStore(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Constructor_rejects_empty_or_whitespace_path(string databasePath)
    {
        Assert.Throws<ArgumentException>(() => new LocalStore(databasePath));
    }

    [Fact]
    public async Task SaveSnapshot_rejects_null_snapshot()
    {
        using var directory = new TemporaryDirectory();
        var store = new LocalStore(Path.Combine(directory.Path, "widget.db"));

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            store.SaveSnapshotAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveSettings_rejects_null_settings()
    {
        using var directory = new TemporaryDirectory();
        var store = new LocalStore(Path.Combine(directory.Path, "widget.db"));

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            store.SaveSettingsAsync(null!, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(11, true)]
    [InlineData(26, true)]
    [InlineData(5, false)]
    [InlineData(8, false)]
    [InlineData(13, false)]
    [InlineData(14, false)]
    public void Corruption_detection_only_accepts_explicit_sqlite_corruption_codes(
        int errorCode,
        bool expected)
    {
        var exception = new SqliteException("test", errorCode);

        Assert.Equal(expected, IsCorruptionException(exception));
    }

    [Fact]
    public void Corruption_detection_does_not_accept_cancellation()
    {
        Assert.False(IsCorruptionException(new OperationCanceledException()));
    }

    [Fact]
    public void Default_database_path_is_under_local_application_data()
    {
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeepSeekSpendWidget",
            "widget.db");

        Assert.Equal(expected, LocalStore.GetDefaultDatabasePath());
    }

    [Fact]
    public async Task Initialize_creates_database_with_default_state()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "nested", "widget.db");
        var store = new LocalStore(databasePath);

        await store.InitializeAsync(TestContext.Current.CancellationToken);
        var state = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.True(File.Exists(databasePath));
        Assert.Null(state.Snapshot);
        Assert.True(state.Settings.IsVisible);
        Assert.False(state.Settings.IsTopmost);
        Assert.True(state.Settings.IsAutostartEnabled);
        Assert.Null(state.Settings.Left);
        Assert.Null(state.Settings.Top);
    }

    [Fact]
    public async Task Save_round_trips_snapshot_and_settings_through_a_new_store()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "widget.db");
        var snapshot = WidgetSnapshot.Create(
            "CNY",
            1234567890.123456789012345678m,
            0.000000000000000001m,
            987654321.987654321987654321m,
            123456789012345678.123456789m,
            0.876543211m,
            123456789012345679m,
            new DateTimeOffset(2026, 7, 17, 12, 34, 56, 789, TimeSpan.FromHours(5.75)),
            "Asia/Kathmandu");
        var settings = new AppSettings
        {
            IsVisible = false,
            IsTopmost = true,
            IsAutostartEnabled = false,
            Left = -123.456789,
            Top = 987.654321,
        };
        var writer = new LocalStore(databasePath);
        await writer.InitializeAsync(TestContext.Current.CancellationToken);

        await writer.SaveSnapshotAsync(snapshot, TestContext.Current.CancellationToken);
        await writer.SaveSettingsAsync(settings, TestContext.Current.CancellationToken);

        var reader = new LocalStore(databasePath);
        await reader.InitializeAsync(TestContext.Current.CancellationToken);
        var state = await reader.LoadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(state.Snapshot);
        Assert.Equal(snapshot.Currency, state.Snapshot.Currency);
        Assert.Equal(snapshot.CurrentBalance, state.Snapshot.CurrentBalance);
        Assert.Equal(snapshot.TodayCost, state.Snapshot.TodayCost);
        Assert.Equal(snapshot.MonthCost, state.Snapshot.MonthCost);
        Assert.Equal(snapshot.TodayInputTokens, state.Snapshot.TodayInputTokens);
        Assert.Equal(snapshot.TodayOutputTokens, state.Snapshot.TodayOutputTokens);
        Assert.Equal(snapshot.TodayTotalTokens, state.Snapshot.TodayTotalTokens);
        Assert.Equal(snapshot.ObservedAt, state.Snapshot.ObservedAt);
        Assert.Equal(snapshot.ObservedAt.Offset, state.Snapshot.ObservedAt.Offset);
        Assert.Equal(snapshot.BillingTimeZone, state.Snapshot.BillingTimeZone);
        Assert.Equal(settings.IsVisible, state.Settings.IsVisible);
        Assert.Equal(settings.IsTopmost, state.Settings.IsTopmost);
        Assert.Equal(settings.IsAutostartEnabled, state.Settings.IsAutostartEnabled);
        Assert.Equal(settings.Left, state.Settings.Left);
        Assert.Equal(settings.Top, state.Settings.Top);
        Assert.NotSame(settings, state.Settings);
    }

    [Fact]
    public async Task Repeated_saves_replace_the_single_snapshot_and_settings_rows()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "widget.db");
        var firstSnapshot = CreateSnapshot("CNY", 1m, 2m, 3m, 4m, 5m);
        var latestSnapshot = CreateSnapshot("USD", 10m, 20m, 30m, 40m, 50m);
        var firstSettings = new AppSettings { IsVisible = true, Left = 1, Top = 2 };
        var latestSettings = new AppSettings
        {
            IsVisible = false,
            IsTopmost = true,
            IsAutostartEnabled = false,
            Left = 3,
            Top = 4,
        };
        var store = new LocalStore(databasePath);
        await store.InitializeAsync(TestContext.Current.CancellationToken);

        await store.SaveSnapshotAsync(firstSnapshot, TestContext.Current.CancellationToken);
        await store.SaveSnapshotAsync(latestSnapshot, TestContext.Current.CancellationToken);
        await store.SaveSettingsAsync(firstSettings, TestContext.Current.CancellationToken);
        await store.SaveSettingsAsync(latestSettings, TestContext.Current.CancellationToken);

        var state = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(latestSnapshot, state.Snapshot);
        Assert.Equal(latestSettings, state.Settings);
        Assert.Equal(1L, await CountRowsAsync(databasePath, "snapshot"));
        Assert.Equal(1L, await CountRowsAsync(databasePath, "settings"));
    }

    [Fact]
    public async Task Initialize_renames_invalid_database_and_recreates_default_state()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "widget.db");
        await File.WriteAllBytesAsync(
            databasePath,
            [0x13, 0x37, 0x00, 0xFF, 0x42],
            TestContext.Current.CancellationToken);
        var store = new LocalStore(databasePath);

        await store.InitializeAsync(TestContext.Current.CancellationToken);
        var state = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.True(File.Exists(databasePath));
        Assert.Null(state.Snapshot);
        Assert.Equal(AppSettings.Default, state.Settings);
        var corruptFiles = Directory.GetFiles(directory.Path, "widget.db.*.corrupt");
        var corruptFile = Assert.Single(corruptFiles);
        Assert.Equal(
            new byte[] { 0x13, 0x37, 0x00, 0xFF, 0x42 },
            await File.ReadAllBytesAsync(corruptFile, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Recovery_isolates_all_sidecars_before_recreating_the_database()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "widget.db");
        var sidecars = new Dictionary<string, byte[]>
        {
            ["-journal"] = [0x01],
            ["-wal"] = [0x02],
            ["-shm"] = [0x03],
        };
        File.WriteAllBytes(databasePath, [0x13, 0x37]);
        foreach (var (suffix, contents) in sidecars)
            File.WriteAllBytes(databasePath + suffix, contents);
        var store = new LocalStore(databasePath);

        MoveCorruptDatabase(store);

        Assert.False(File.Exists(databasePath));
        Assert.All(sidecars.Keys, suffix => Assert.False(File.Exists(databasePath + suffix)));
        var corruptPath = Assert.Single(
            Directory.GetFiles(directory.Path, "widget.db.*.corrupt"),
            path => path.EndsWith(".corrupt", StringComparison.Ordinal));
        Assert.Equal(new byte[] { 0x13, 0x37 }, File.ReadAllBytes(corruptPath));
        foreach (var (suffix, contents) in sidecars)
            Assert.Equal(contents, File.ReadAllBytes(corruptPath + suffix));

        await store.InitializeAsync(TestContext.Current.CancellationToken);
        var state = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Null(state.Snapshot);
        Assert.Equal(AppSettings.Default, state.Settings);
    }

    [Fact]
    public void Recovery_keeps_main_database_when_a_sidecar_cannot_be_moved()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "widget.db");
        File.WriteAllBytes(databasePath, [0x13, 0x37]);
        File.WriteAllBytes(databasePath + "-journal", [0x01]);
        File.WriteAllBytes(databasePath + "-wal", [0x02]);
        File.WriteAllBytes(databasePath + "-shm", [0x03]);
        var store = new LocalStore(databasePath);
        using var lockedSidecar = new FileStream(
            databasePath + "-wal",
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);

        var exception = Assert.Throws<TargetInvocationException>(() => MoveCorruptDatabase(store));

        Assert.IsType<IOException>(exception.InnerException);
        Assert.True(File.Exists(databasePath));
        Assert.True(File.Exists(databasePath + "-wal"));
        Assert.True(File.Exists(databasePath + "-shm"));
    }

    private static WidgetSnapshot CreateSnapshot(
        string currency,
        decimal currentBalance,
        decimal todayCost,
        decimal monthCost,
        decimal inputTokens,
        decimal outputTokens)
    {
        return WidgetSnapshot.Create(
            currency,
            currentBalance,
            todayCost,
            monthCost,
            inputTokens,
            outputTokens,
            inputTokens + outputTokens,
            new DateTimeOffset(2026, 7, 17, 12, 30, 0, TimeSpan.FromHours(8)),
            "Asia/Shanghai");
    }

    private static async Task<long> CountRowsAsync(string databasePath, string tableName)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false,
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static bool IsCorruptionException(Exception exception)
    {
        var method = typeof(LocalStore).GetMethod(
            "IsCorruptionException",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return (bool)method.Invoke(null, [exception])!;
    }

    private static void MoveCorruptDatabase(LocalStore store)
    {
        var method = typeof(LocalStore).GetMethod(
            "MoveCorruptDatabase",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        method.Invoke(store, null);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"DeepSeekSpendWidget.Tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
