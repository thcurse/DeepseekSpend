using DeepSeekSpendWidget.Models;
using DeepSeekSpendWidget.Services;
using DeepSeekSpendWidget.Storage;
using Microsoft.Data.Sqlite;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DeepSeekSpendWidget.Tests;

public sealed class PrivacyPersistenceTests
{
    private static readonly string[] ForbiddenPersistenceTerms =
    [
        "authorization",
        "cookie",
        "access_token",
        "refresh_token",
        "password",
        "api_key",
        "bearer",
        "raw_json",
        "response_body",
        "request_header",
        "session_token",
    ];

    private static readonly IReadOnlyDictionary<string, string[]> ExpectedBusinessSchema =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["snapshot"] =
            [
                "id",
                "currency",
                "current_balance",
                "today_cost",
                "month_cost",
                "today_input_tokens",
                "today_output_tokens",
                "today_total_tokens",
                "observed_at",
                "billing_time_zone",
            ],
            ["settings"] =
            [
                "id",
                "is_visible",
                "is_topmost",
                "is_autostart_enabled",
                "window_left",
                "window_top",
            ],
        };

    [Fact]
    public async Task LocalStore_persists_only_the_aggregate_snapshot_and_settings_schema()
    {
        const string sentinelSecret = "privacy-sentinel-session-secret-7f34c1a9";
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "widget.db");
        var store = new LocalStore(databasePath);
        await store.InitializeAsync(TestContext.Current.CancellationToken);
        await store.SaveSnapshotAsync(
            WidgetSnapshot.Create(
                "CNY",
                123.456m,
                7.89m,
                42.01m,
                123456m,
                7890m,
                131346m,
                new DateTimeOffset(2026, 7, 17, 13, 14, 15, TimeSpan.FromHours(8)),
                "Asia/Shanghai"),
            TestContext.Current.CancellationToken);
        await store.SaveSettingsAsync(
            new AppSettings
            {
                IsVisible = false,
                IsTopmost = true,
                IsAutostartEnabled = false,
                Left = 321.5,
                Top = 654.25,
            },
            TestContext.Current.CancellationToken);

        var schema = await ReadSchemaAsync(databasePath);

        Assert.Equal(
            ExpectedBusinessSchema.Keys.Order(StringComparer.Ordinal),
            schema.Keys
                .Where(name => !IsAllowedMetadataTable(name))
                .Order(StringComparer.Ordinal));
        foreach (var (tableName, expectedColumns) in ExpectedBusinessSchema)
        {
            Assert.True(schema.TryGetValue(tableName, out var table), $"Missing table: {tableName}");
            Assert.Equal(expectedColumns, table.Columns);
            Assert.Equal(1, table.RowCount);
        }

        var persistedNamesAndSql = string.Join(
            "\n",
            schema.SelectMany(pair =>
                pair.Value.Columns.Prepend(pair.Key).Append(pair.Value.CreateSql)));
        foreach (var forbiddenTerm in ForbiddenPersistenceTerms)
        {
            Assert.False(
                persistedNamesAndSql.Contains(forbiddenTerm, StringComparison.OrdinalIgnoreCase),
                $"SQLite schema contains forbidden persistence term '{forbiddenTerm}'.");
        }

        var databaseBytes = await File.ReadAllBytesAsync(
            databasePath,
            TestContext.Current.CancellationToken);
        Assert.False(ContainsBytes(databaseBytes, Encoding.UTF8.GetBytes(sentinelSecret)));
        Assert.False(ContainsBytes(databaseBytes, Encoding.Unicode.GetBytes(sentinelSecret)));
    }

    [Fact]
    public void Production_sources_do_not_read_credentials_or_persist_response_candidates()
    {
        var repositoryRoot = FindRepositoryRoot();
        var productionProjectPath = Path.Combine(
            repositoryRoot,
            "src",
            "DeepSeekSpendWidget",
            "DeepSeekSpendWidget.csproj");
        var sources = ReadProductionSources(productionProjectPath);

        AssertNoPattern(
            sources,
            @"(?:\.\s*CookieManager\b|\bCoreWebView2CookieManager\b|\bGetCookiesAsync?\s*\()",
            "WebView2 cookie API access");
        AssertNoPattern(
            sources,
            @"\brequest\s*\.\s*Headers\b",
            "request header collection access");
        AssertNoPattern(
            sources,
            @"\b(?:GetHeader|Contains)\s*\(\s*""Authorization""",
            "Authorization header access");

        var persistedPayloadTypes = typeof(LocalStore)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => method.Name.Contains("Save", StringComparison.Ordinal)
                && method.ReturnType == typeof(Task))
            .SelectMany(method => method.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Where(type => type != typeof(CancellationToken))
            .Distinct()
            .ToArray();
        Assert.Equal(
            new[] { typeof(AppSettings), typeof(WidgetSnapshot) }.OrderBy(type => type.FullName),
            persistedPayloadTypes.OrderBy(type => type.FullName));
        AssertNoPattern(
            sources,
            @"\b(?:_store|store|localStore)\s*(?:!|\?)?\s*\.\s*Save\w*Async\s*\([^;\r\n]*(?:SanitizedJson|ResponseCandidate|candidate\.Projection)",
            "response candidate persistence");
    }

    [Fact]
    public void Every_failure_uses_a_fixed_safe_error_code()
    {
        var expectedCodes = new Dictionary<UsageRefreshFailure, string>
        {
            [UsageRefreshFailure.LoginRequired] = "login_required",
            [UsageRefreshFailure.AdapterIncompatible] = "adapter_incompatible",
            [UsageRefreshFailure.Timeout] = "refresh_timeout",
            [UsageRefreshFailure.Network] = "network_error",
        };
        var failures = Enum.GetValues<UsageRefreshFailure>()
            .Where(failure => failure != UsageRefreshFailure.None)
            .ToArray();

        Assert.Equal(expectedCodes.Keys.Order(), failures.Order());
        foreach (var failure in failures)
        {
            var result = UsageRefreshResult.Failed(failure);

            Assert.Equal(expectedCodes[failure], result.ErrorCode);
            Assert.Matches("^[a-z][a-z0-9_]*$", result.ErrorCode!);
            Assert.DoesNotContain(' ', result.ErrorCode!);
            Assert.DoesNotContain("://", result.ErrorCode!, StringComparison.Ordinal);
            Assert.DoesNotContain("Exception", result.ErrorCode!, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<IReadOnlyDictionary<string, TableSchema>> ReadSchemaAsync(
        string databasePath)
    {
        var result = new Dictionary<string, TableSchema>(StringComparer.OrdinalIgnoreCase);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var schemaCommand = connection.CreateCommand();
        schemaCommand.CommandText =
            "SELECT name, sql FROM sqlite_master WHERE type = 'table' ORDER BY name;";
        var tables = new List<(string Name, string CreateSql)>();
        await using (var reader = await schemaCommand.ExecuteReaderAsync(
            TestContext.Current.CancellationToken))
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                tables.Add((reader.GetString(0), reader.IsDBNull(1) ? string.Empty : reader.GetString(1)));
        }

        foreach (var (tableName, createSql) in tables)
        {
            var columnsCommand = connection.CreateCommand();
            columnsCommand.CommandText = $"PRAGMA table_info(\"{tableName}\");";
            var columns = new List<string>();
            await using (var reader = await columnsCommand.ExecuteReaderAsync(
                TestContext.Current.CancellationToken))
            {
                while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                    columns.Add(reader.GetString(1));
            }

            var countCommand = connection.CreateCommand();
            countCommand.CommandText = $"SELECT COUNT(*) FROM \"{tableName}\";";
            var rowCount = Convert.ToInt32(
                await countCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken));
            result.Add(tableName, new TableSchema(columns.ToArray(), createSql, rowCount));
        }

        return result;
    }

    private static bool IsAllowedMetadataTable(string tableName)
    {
        return tableName.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase)
            || tableName.Equals("schema_version", StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DeepSeekSpendWidget.sln"))
                && Directory.Exists(Path.Combine(directory.FullName, "src", "DeepSeekSpendWidget")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate the DeepSeekSpendWidget repository root from the test output directory.");
    }

    private static IReadOnlyList<SourceFile> ReadProductionSources(string projectPath)
    {
        var projectDirectory = Path.GetDirectoryName(projectPath)!;
        var paths = Directory
            .EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !HasBuildOutputSegment(path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var project = XDocument.Load(projectPath);
        foreach (var compileElement in project.Descendants()
                     .Where(element => element.Name.LocalName == "Compile"))
        {
            var include = compileElement.Attribute("Include")?.Value;
            if (string.IsNullOrWhiteSpace(include) || include.Contains('*', StringComparison.Ordinal))
                continue;

            paths.Add(Path.GetFullPath(Path.Combine(projectDirectory, include)));
        }

        return paths
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => new SourceFile(path, File.ReadAllText(path)))
            .ToArray();
    }

    private static bool HasBuildOutputSegment(string path)
    {
        var segments = Path.GetRelativePath(FindRepositoryRoot(), path)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Any(segment =>
            segment.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertNoPattern(
        IEnumerable<SourceFile> sources,
        string pattern,
        string description)
    {
        var regex = new Regex(
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var match = sources
            .Select(source => (Source: source, Match: regex.Match(source.Contents)))
            .FirstOrDefault(candidate => candidate.Match.Success);

        Assert.False(
            match.Match?.Success ?? false,
            $"Production source '{match.Source?.Path}' contains forbidden {description}.");
    }

    private static bool ContainsBytes(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        return needle.Length > 0 && haystack.IndexOf(needle) >= 0;
    }

    private sealed record TableSchema(string[] Columns, string CreateSql, int RowCount);

    private sealed record SourceFile(string Path, string Contents);

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"DeepSeekSpendWidget.PrivacyTests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
