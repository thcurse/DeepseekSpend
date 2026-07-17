using DeepSeekSpendWidget.Models;
using DeepSeekSpendWidget.Services;
using Microsoft.Data.Sqlite;
using System.Globalization;
using System.IO;

namespace DeepSeekSpendWidget.Storage;

internal sealed class LocalStore : IWidgetStateStore
{
    private readonly string _databasePath;

    internal LocalStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        var directoryPath = Path.GetDirectoryName(_databasePath)!;
        Directory.CreateDirectory(directoryPath);
    }

    internal static string GetDefaultDatabasePath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeepSeekSpendWidget",
            "widget.db");
    }

    internal async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await InitializeDatabaseAsync(cancellationToken);
            _ = await LoadAsync(cancellationToken);
        }
        catch (Exception exception) when (IsCorruptionException(exception))
        {
            MoveCorruptDatabase();
            await InitializeDatabaseAsync(cancellationToken);
            _ = await LoadAsync(cancellationToken);
        }
    }

    private async Task InitializeDatabaseAsync(CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS snapshot (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                currency TEXT NOT NULL,
                current_balance TEXT NOT NULL,
                today_cost TEXT NOT NULL,
                month_cost TEXT NOT NULL,
                today_input_tokens TEXT NOT NULL,
                today_output_tokens TEXT NOT NULL,
                today_total_tokens TEXT NOT NULL,
                observed_at TEXT NOT NULL,
                billing_time_zone TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS settings (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                is_visible INTEGER NOT NULL,
                is_topmost INTEGER NOT NULL,
                is_autostart_enabled INTEGER NOT NULL,
                window_left REAL NULL,
                window_top REAL NULL
            );

            INSERT INTO settings (
                id,
                is_visible,
                is_topmost,
                is_autostart_enabled,
                window_left,
                window_top)
            VALUES (1, 1, 0, 1, NULL, NULL)
            ON CONFLICT(id) DO NOTHING;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal async Task<StoredState> LoadAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var settings = await LoadSettingsAsync(connection, cancellationToken);
        var snapshot = await LoadSnapshotAsync(connection, cancellationToken);
        return new StoredState(snapshot, settings);
    }

    internal async Task SaveSnapshotAsync(
        WidgetSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO snapshot (
                id,
                currency,
                current_balance,
                today_cost,
                month_cost,
                today_input_tokens,
                today_output_tokens,
                today_total_tokens,
                observed_at,
                billing_time_zone)
            VALUES (
                1,
                $currency,
                $currentBalance,
                $todayCost,
                $monthCost,
                $todayInputTokens,
                $todayOutputTokens,
                $todayTotalTokens,
                $observedAt,
                $billingTimeZone)
            ON CONFLICT(id) DO UPDATE SET
                currency = excluded.currency,
                current_balance = excluded.current_balance,
                today_cost = excluded.today_cost,
                month_cost = excluded.month_cost,
                today_input_tokens = excluded.today_input_tokens,
                today_output_tokens = excluded.today_output_tokens,
                today_total_tokens = excluded.today_total_tokens,
                observed_at = excluded.observed_at,
                billing_time_zone = excluded.billing_time_zone;
            """;
        command.Parameters.AddWithValue("$currency", snapshot.Currency);
        command.Parameters.AddWithValue(
            "$currentBalance",
            snapshot.CurrentBalance.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$todayCost",
            snapshot.TodayCost.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$monthCost",
            snapshot.MonthCost.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$todayInputTokens",
            snapshot.TodayInputTokens.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$todayOutputTokens",
            snapshot.TodayOutputTokens.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$todayTotalTokens",
            snapshot.TodayTotalTokens.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$observedAt",
            snapshot.ObservedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$billingTimeZone", snapshot.BillingTimeZone);

        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    Task<StoredState> IWidgetStateStore.LoadAsync(CancellationToken cancellationToken) =>
        LoadAsync(cancellationToken);

    Task IWidgetStateStore.SaveSnapshotAsync(
        WidgetSnapshot snapshot,
        CancellationToken cancellationToken) => SaveSnapshotAsync(snapshot, cancellationToken);

    internal async Task SaveSettingsAsync(
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO settings (
                id,
                is_visible,
                is_topmost,
                is_autostart_enabled,
                window_left,
                window_top)
            VALUES (1, $isVisible, $isTopmost, $isAutostartEnabled, $windowLeft, $windowTop)
            ON CONFLICT(id) DO UPDATE SET
                is_visible = excluded.is_visible,
                is_topmost = excluded.is_topmost,
                is_autostart_enabled = excluded.is_autostart_enabled,
                window_left = excluded.window_left,
                window_top = excluded.window_top;
            """;
        command.Parameters.AddWithValue("$isVisible", settings.IsVisible ? 1 : 0);
        command.Parameters.AddWithValue("$isTopmost", settings.IsTopmost ? 1 : 0);
        command.Parameters.AddWithValue(
            "$isAutostartEnabled",
            settings.IsAutostartEnabled ? 1 : 0);
        command.Parameters.AddWithValue("$windowLeft", (object?)settings.Left ?? DBNull.Value);
        command.Parameters.AddWithValue("$windowTop", (object?)settings.Top ?? DBNull.Value);

        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<AppSettings> LoadSettingsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT is_visible, is_topmost, is_autostart_enabled, window_left, window_top
            FROM settings
            WHERE id = 1;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidDataException("The settings row is missing.");

        return new AppSettings
        {
            IsVisible = reader.GetInt64(0) != 0,
            IsTopmost = reader.GetInt64(1) != 0,
            IsAutostartEnabled = reader.GetInt64(2) != 0,
            Left = reader.IsDBNull(3) ? null : reader.GetDouble(3),
            Top = reader.IsDBNull(4) ? null : reader.GetDouble(4),
        };
    }

    private static async Task<WidgetSnapshot?> LoadSnapshotAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT
                currency,
                current_balance,
                today_cost,
                month_cost,
                today_input_tokens,
                today_output_tokens,
                today_total_tokens,
                observed_at,
                billing_time_zone
            FROM snapshot
            WHERE id = 1;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        try
        {
            return WidgetSnapshot.Create(
                reader.GetString(0),
                ParseDecimal(reader.GetString(1)),
                ParseDecimal(reader.GetString(2)),
                ParseDecimal(reader.GetString(3)),
                ParseDecimal(reader.GetString(4)),
                ParseDecimal(reader.GetString(5)),
                ParseDecimal(reader.GetString(6)),
                DateTimeOffset.ParseExact(
                    reader.GetString(7),
                    "O",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind),
                reader.GetString(8));
        }
        catch (Exception exception) when (
            exception is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidDataException("The cached snapshot is invalid.", exception);
        }
    }

    private static decimal ParseDecimal(string value)
    {
        return decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);
    }

    private static bool IsCorruptionException(Exception exception)
    {
        return exception is SqliteException { SqliteErrorCode: 11 or 26 }
            or InvalidDataException
            or FormatException
            or ArgumentException
            or InvalidCastException
            or OverflowException;
    }

    private void MoveCorruptDatabase()
    {
        if (!File.Exists(_databasePath))
            return;

        var sidecarSuffixes = new[] { "-journal", "-wal", "-shm" };
        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        string corruptPath;
        do
        {
            corruptPath = $"{_databasePath}.{timestamp}.{Guid.NewGuid():N}.corrupt";
        }
        while (File.Exists(corruptPath)
            || sidecarSuffixes.Any(suffix => File.Exists(corruptPath + suffix)));

        foreach (var suffix in sidecarSuffixes)
        {
            var sidecarPath = _databasePath + suffix;
            if (File.Exists(sidecarPath))
                File.Move(sidecarPath, corruptPath + suffix);
        }

        foreach (var suffix in sidecarSuffixes)
        {
            if (File.Exists(_databasePath + suffix))
                throw new IOException("A SQLite sidecar remained in place during recovery.");
        }

        File.Move(_databasePath, corruptPath);
    }

    private SqliteConnection CreateConnection()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Pooling = false,
        }.ToString();
        return new SqliteConnection(connectionString);
    }
}
