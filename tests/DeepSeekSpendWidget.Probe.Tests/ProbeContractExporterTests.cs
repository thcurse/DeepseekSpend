using System.Diagnostics;
using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class ProbeContractExporterTests
{
    [Fact]
    public async Task ExportAsync_writes_only_safe_paths_and_zeroed_fixtures()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            var verdict = new ProbeVerdict(
                SessionRestored: true,
                PortalNumbersMatched: true,
                ConfirmedAt: new DateTimeOffset(2026, 7, 16, 8, 30, 0, TimeSpan.Zero));

            await ProbeContractExporter.ExportAsync(root, candidates, assignments, verdict);

            var contract = await File.ReadAllTextAsync(
                Path.Combine(root, "contract.json"),
                TestContext.Current.CancellationToken);
            var fixtures = await ReadFixtureTextAsync(root);

            Assert.Contains("TodayTotalTokens", contract);
            Assert.DoesNotContain("128640", contract);
            Assert.DoesNotContain("128640", fixtures);
            Assert.Contains("\"total_tokens\": 0", fixtures);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_rejects_inconsistent_token_arithmetic()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData(10, 20, 31);
            var verdict = new ProbeVerdict(true, true, DateTimeOffset.UtcNow);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => ProbeContractExporter.ExportAsync(root, candidates, assignments, verdict));

            Assert.Contains("input + output", exception.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_rejects_unsafe_identifier_json_paths()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            assignments[0] = assignments[0] with
            {
                JsonPath = "$.accounts.3f14a950-72e6-4d32-a202-2d20f0c13f66.balance",
            };
            var verdict = new ProbeVerdict(true, true, DateTimeOffset.UtcNow);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => ProbeContractExporter.ExportAsync(root, candidates, assignments, verdict));

            Assert.Contains("unsafe JSON path", exception.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("$.my_cookie.value")]
    [InlineData("$.api_key_backup")]
    public async Task ExportAsync_rejects_sensitive_json_path_fragments(string jsonPath)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            assignments[0] = assignments[0] with { JsonPath = jsonPath };
            var verdict = new ProbeVerdict(true, true, DateTimeOffset.UtcNow);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => ProbeContractExporter.ExportAsync(root, candidates, assignments, verdict));

            Assert.Contains("unsafe JSON path", exception.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("https://platform.deepseek.com/api/balance?access_token=live")]
    [InlineData("https://platform.deepseek.com/api/other-balance")]
    public async Task ExportAsync_rejects_assignment_endpoint_tampering_before_writing(
        string endpoint)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            assignments[0] = assignments[0] with { EndpointPath = endpoint };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("http://platform.deepseek.com/api/balance")]
    [InlineData("https://platform.deepseek.com/api/balance?secret=live")]
    [InlineData("https://platform.deepseek.com/api/balance#secret")]
    [InlineData("https://alice:secret@platform.deepseek.com/api/balance")]
    [InlineData("https://platform.deepseek.com/api/accounts/3f14a950-72e6-4d32-a202-2d20f0c13f66/balance")]
    public async Task ExportAsync_rejects_noncanonical_candidate_endpoints(string endpoint)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            candidates[0] = candidates[0] with { EndpointPath = endpoint };
            assignments[0] = assignments[0] with { EndpointPath = endpoint };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_accepts_canonical_redacted_endpoint_segments()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            const string endpoint =
                "https://platform.deepseek.com/api/accounts/{id}/balance";
            candidates[0] = candidates[0] with { EndpointPath = endpoint };
            assignments[0] = assignments[0] with { EndpointPath = endpoint };

            await ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow));

            var contract = await File.ReadAllTextAsync(
                Path.Combine(root, "contract.json"),
                TestContext.Current.CancellationToken);
            Assert.Contains(endpoint, contract);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("GET\r\nX-Secret: live")]
    [InlineData("secret")]
    [InlineData("THIS-METHOD-IS-TOO-LONG")]
    public async Task ExportAsync_rejects_unsafe_candidate_methods(string method)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            candidates[0] = candidates[0] with { Method = method };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(500, "application/json")]
    [InlineData(200, "text/plain")]
    public async Task ExportAsync_rechecks_candidate_capture_policy(
        int statusCode,
        string contentType)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            candidates[0] = candidates[0] with
            {
                StatusCode = statusCode,
                ContentType = contentType,
            };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_normalizes_method_and_strips_content_type_parameters()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            candidates[0] = candidates[0] with
            {
                Method = "post",
                ContentType = "application/json; profile=\"live-secret\"",
            };

            await ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow));

            var fixtures = await ReadFixtureTextAsync(root);
            Assert.Contains("\"method\": \"POST\"", fixtures);
            Assert.Contains("\"contentType\": \"application/json\"", fixtures);
            Assert.DoesNotContain("live-secret", fixtures);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_rejects_nonstandard_method_payloads_without_replacing_old_output()
    {
        var parent = CreateTemporaryDirectory();
        var root = Path.Combine(parent, "contract");
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(root, "contract.json"),
                "old-contract-marker",
                TestContext.Current.CancellationToken);
            var before = ReadDirectorySnapshot(root);
            var (candidates, assignments) = CreateExportData();
            candidates[0] = candidates[0] with { Method = "ACCESSTOKEN" };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Equal(before, ReadDirectorySnapshot(root));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_collapses_vendor_json_media_types_to_application_json()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            candidates[0] = candidates[0] with
            {
                ContentType = "application/vnd.access-token+json; profile=\"live-secret\"",
            };

            await ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow));

            var fixtures = await ReadFixtureTextAsync(root);
            Assert.Contains("\"contentType\": \"application/json\"", fixtures);
            Assert.DoesNotContain("access-token", fixtures);
            Assert.DoesNotContain("live-secret", fixtures);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("{\"total_tokens\":128640}")]
    [InlineData("{\"total_tokens\":1e-100}")]
    [InlineData("{\"balance\":0e12345678901234567890}")]
    [InlineData("{\"balance\":-0}")]
    [InlineData("{\"balance\":0.0}")]
    [InlineData("{\"balance\":0e0}")]
    [InlineData("{\"name\":\"alice@example.com\"}")]
    [InlineData("{\"total_tokens\":0,\"total_tokens\":0}")]
    [InlineData("{\"accessToken\":0}")]
    [InlineData("{\"owner@example.com\":0}")]
    [InlineData("{\"accounts\":{\"ab12\":{\"balance\":0}}}")]
    [InlineData("{\"accounts\":{\"a1\":{\"balance\":0}}}")]
    [InlineData("{\"active\":true}")]
    [InlineData("{\"redacted_secret\":0}")]
    [InlineData("{invalid")]
    public async Task ExportAsync_rejects_unsafe_sanitized_fixtures_before_writing(
        string sanitizedJson)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            candidates[0] = candidates[0] with
            {
                Projection = candidates[0].Projection with { SanitizedJson = sanitizedJson },
            };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_rejects_fixtures_deeper_than_the_projection_limit()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            var sanitizedJson = string.Concat(Enumerable.Repeat("{\"data\":", 66))
                + "0"
                + new string('}', 66);
            candidates[0] = candidates[0] with
            {
                Projection = candidates[0].Projection with { SanitizedJson = sanitizedJson },
            };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_accepts_only_stable_projection_markers()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            const string sanitizedJson = """
                {
                  "redacted_secret": "<redacted>",
                  "redacted_secret_2": "<redacted>",
                  "{id}": { "balance": 0 },
                  "{id}_2": [0, false, null],
                  "redacted_truncated": true,
                  "redacted_truncated_2": true,
                  "data": [{ "total_tokens": 0 }]
                }
                """;
            candidates[0] = candidates[0] with
            {
                Projection = candidates[0].Projection with { SanitizedJson = sanitizedJson },
            };

            await ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow));

            Assert.True(File.Exists(Path.Combine(root, "contract.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_accepts_safe_schema_fields_inside_identity_collections()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            candidates[0] = candidates[0] with
            {
                Projection = candidates[0].Projection with
                {
                    SanitizedJson =
                        "{\"accounts\":{\"id\":\"<redacted>\",\"balance\":0,\"unknown_field\":false}}",
                },
            };

            await ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow));

            Assert.True(File.Exists(Path.Combine(root, "contract.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_ignores_unreferenced_unsafe_candidates()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            candidates.Add(new ResponseCandidate(
                Guid.NewGuid(),
                "ACCESSTOKEN",
                "http://example.org/api/secret?access_token=live",
                500,
                "text/plain; secret=live",
                DateTimeOffset.UtcNow,
                new JsonShapeProjection(
                    "{\"secret\":\"unreferenced-secret\"}",
                    [new NumericLeaf("$.secret", 999m)])));

            await ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow));

            var fixtures = await ReadFixtureTextAsync(root);
            Assert.DoesNotContain("unreferenced-secret", fixtures);
            Assert.Equal(6, Directory.GetFiles(Path.Combine(root, "fixtures")).Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("$.accessToken.value")]
    [InlineData("$.apiKey.value")]
    [InlineData("$.owner@example.com.balance")]
    [InlineData("$.accounts.ab12.balance")]
    public async Task ExportAsync_rejects_unsafe_structured_json_paths(string jsonPath)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            assignments[0] = assignments[0] with { JsonPath = jsonPath };

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Contains("unsafe JSON path", exception.Message);
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("balance")]
    [InlineData("$..balance")]
    [InlineData("$.data[-1]")]
    [InlineData("$.data[00].total")]
    [InlineData("$.data[12345678901234567890].total")]
    [InlineData("$.data[0]tail")]
    [InlineData("$.")]
    public async Task ExportAsync_rejects_malformed_json_paths(string jsonPath)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            assignments[0] = assignments[0] with { JsonPath = jsonPath };

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Contains("unsafe JSON path", exception.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_accepts_array_indexes_in_structured_json_paths()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            const string jsonPath = "$.data[0].total_tokens";
            assignments[0] = assignments[0] with { JsonPath = jsonPath };
            candidates[0] = candidates[0] with
            {
                Projection = new JsonShapeProjection(
                    "{\"data\":[{\"total_tokens\":0}]}",
                    [new NumericLeaf(jsonPath, 86.42m)]),
            };

            await ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow));

            var contract = await File.ReadAllTextAsync(
                Path.Combine(root, "contract.json"),
                TestContext.Current.CancellationToken);
            Assert.Contains(jsonPath, contract);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_rejects_duplicate_candidate_ids_before_writing()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            candidates[1] = candidates[1] with { Id = candidates[0].Id };

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Contains("Candidate IDs", exception.Message);
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("duplicate", "exactly one supported numeric leaf")]
    [InlineData("missing", "exactly one supported numeric leaf")]
    [InlineData("unsupported", "unsupported numeric leaf")]
    public async Task ExportAsync_rejects_ambiguous_numeric_mappings(
        string problem,
        string expectedMessage)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            var projection = candidates[0].Projection;
            projection = problem switch
            {
                "duplicate" => projection with
                {
                    NumericLeaves =
                    [
                        .. projection.NumericLeaves,
                        new NumericLeaf("$.balance", 99m),
                    ],
                },
                "missing" => projection with { NumericLeaves = [] },
                "unsupported" => projection with
                {
                    UnsupportedNumericLeaves =
                    [new UnsupportedNumericLeaf("$.balance", "not exact")],
                },
                _ => throw new ArgumentOutOfRangeException(nameof(problem)),
            };
            candidates[0] = candidates[0] with { Projection = projection };

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Contains(expectedMessage, exception.Message);
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_atomically_replaces_old_fixture_sets()
    {
        var parent = CreateTemporaryDirectory();
        var root = Path.Combine(parent, "contract");
        try
        {
            var oldFixtures = Path.Combine(root, "fixtures");
            Directory.CreateDirectory(oldFixtures);
            await File.WriteAllTextAsync(
                Path.Combine(oldFixtures, "response-99.json"),
                "old fixture",
                TestContext.Current.CancellationToken);
            var (candidates, assignments) = CreateExportData();

            await ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow));

            Assert.False(File.Exists(Path.Combine(oldFixtures, "response-99.json")));
            Assert.Equal(6, Directory.GetFiles(oldFixtures, "response-*.json").Length);
            Assert.Equal([root], Directory.GetDirectories(parent));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_preserves_the_complete_old_export_when_validation_fails()
    {
        var parent = CreateTemporaryDirectory();
        var root = Path.Combine(parent, "contract");
        try
        {
            var oldFixtures = Path.Combine(root, "fixtures");
            Directory.CreateDirectory(oldFixtures);
            await File.WriteAllTextAsync(
                Path.Combine(root, "contract.json"),
                "old-contract-marker",
                TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(
                Path.Combine(oldFixtures, "response-99.json"),
                "old-fixture-marker",
                TestContext.Current.CancellationToken);
            var before = ReadDirectorySnapshot(root);
            var (candidates, assignments) = CreateExportData();
            candidates[0] = candidates[0] with
            {
                Projection = candidates[0].Projection with
                {
                    SanitizedJson = "{\"balance\":86.42}",
                },
            };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Equal(before, ReadDirectorySnapshot(root));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_replaces_read_only_old_exports_without_internal_residue()
    {
        var parent = CreateTemporaryDirectory();
        var root = Path.Combine(parent, "contract");
        try
        {
            var fixtures = Path.Combine(root, "fixtures");
            Directory.CreateDirectory(fixtures);
            await File.WriteAllTextAsync(
                Path.Combine(root, "contract.json"),
                "old-contract-marker",
                TestContext.Current.CancellationToken);
            var staleFixture = Path.Combine(fixtures, "response-99.json");
            await File.WriteAllTextAsync(
                staleFixture,
                "old-fixture-marker",
                TestContext.Current.CancellationToken);
            File.SetAttributes(staleFixture, FileAttributes.ReadOnly);
            var (candidates, assignments) = CreateExportData();

            await ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow));

            var contract = await File.ReadAllTextAsync(
                Path.Combine(root, "contract.json"),
                TestContext.Current.CancellationToken);
            Assert.DoesNotContain("old-contract-marker", contract);
            Assert.False(File.Exists(Path.Combine(root, "fixtures", "response-99.json")));
            Assert.Equal([root], Directory.GetDirectories(parent));
        }
        finally
        {
            ClearReadOnlyRecursively(parent);
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_rejects_output_reparse_points_without_touching_the_target()
    {
        var parent = CreateTemporaryDirectory();
        var root = Path.Combine(parent, "contract");
        var external = Path.Combine(parent, "external");
        var externalFile = Path.Combine(external, "outside.txt");
        const string externalContent = "outside-content";
        try
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(external);
            await File.WriteAllTextAsync(
                Path.Combine(root, "contract.json"),
                "old-contract-marker",
                TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(
                externalFile,
                externalContent,
                TestContext.Current.CancellationToken);
            File.SetAttributes(externalFile, FileAttributes.ReadOnly);
            var link = Path.Combine(root, "external-link");
            await CreateJunctionAsync(link, external);
            var (candidates, assignments) = CreateExportData();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProbeContractExporter.ExportAsync(
                    root,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

            Assert.Contains("reparse point", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(
                "old-contract-marker",
                await File.ReadAllTextAsync(
                    Path.Combine(root, "contract.json"),
                    TestContext.Current.CancellationToken));
            Assert.Equal(
                externalContent,
                await File.ReadAllTextAsync(
                    externalFile,
                    TestContext.Current.CancellationToken));
            Assert.True(File.GetAttributes(externalFile).HasFlag(FileAttributes.ReadOnly));
            Assert.Empty(Directory.GetDirectories(parent, ".contract.stage-*"));
            Assert.Empty(Directory.GetDirectories(parent, ".contract.backup-*"));
        }
        finally
        {
            RemoveKnownExportJunctions(parent, root, "external-link");
            if (File.Exists(externalFile))
                File.SetAttributes(externalFile, FileAttributes.Normal);
            Directory.Delete(parent, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ExportAsync_rejects_missing_output_directories(string? outputDirectory)
    {
        var (candidates, assignments) = CreateExportData();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProbeContractExporter.ExportAsync(
                outputDirectory!,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));
    }

    [Fact]
    public async Task ExportAsync_rejects_a_file_system_root_as_the_output_directory()
    {
        var temporaryDirectory = CreateTemporaryDirectory();
        try
        {
            var fileSystemRoot = Path.GetPathRoot(temporaryDirectory)!;
            var (candidates, assignments) = CreateExportData();

            await Assert.ThrowsAsync<ArgumentException>(() =>
                ProbeContractExporter.ExportAsync(
                    fileSystemRoot,
                    candidates,
                    assignments,
                    new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));
        }
        finally
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private static (List<ResponseCandidate> Candidates, List<MetricAssignment> Assignments)
        CreateExportData(
            decimal inputTokens = 92_480,
            decimal outputTokens = 36_160,
            decimal totalTokens = 128_640)
    {
        var definitions = new[]
        {
            new CandidateDefinition(
                "https://platform.deepseek.com/api/balance",
                "$.balance",
                86.42m,
                "{\"balance\":0}"),
            new CandidateDefinition(
                "https://platform.deepseek.com/api/cost",
                "$.today",
                1.38m,
                "{\"today\":0}"),
            new CandidateDefinition(
                "https://platform.deepseek.com/api/cost",
                "$.month",
                26.75m,
                "{\"month\":0}"),
            new CandidateDefinition(
                "https://platform.deepseek.com/api/tokens",
                "$.input_tokens",
                inputTokens,
                "{\"input_tokens\":0,\"output_tokens\":0,\"total_tokens\":0}"),
            new CandidateDefinition(
                "https://platform.deepseek.com/api/tokens",
                "$.output_tokens",
                outputTokens,
                "{\"input_tokens\":0,\"output_tokens\":0,\"total_tokens\":0}"),
            new CandidateDefinition(
                "https://platform.deepseek.com/api/tokens",
                "$.total_tokens",
                totalTokens,
                "{\"input_tokens\":0,\"output_tokens\":0,\"total_tokens\":0}"),
        };

        var candidates = definitions.Select(definition => new ResponseCandidate(
            Guid.NewGuid(),
            "GET",
            definition.Endpoint,
            200,
            "application/json",
            DateTimeOffset.UtcNow,
            new JsonShapeProjection(
                definition.Fixture,
                [new NumericLeaf(definition.JsonPath, definition.Value)])))
            .ToList();
        var assignments = Enum.GetValues<ProbeMetric>()
            .Select((metric, index) => new MetricAssignment(
                metric,
                candidates[index].Id,
                candidates[index].EndpointPath,
                definitions[index].JsonPath))
            .ToList();

        return (candidates, assignments);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"deepseek-probe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task<string> ReadFixtureTextAsync(string root)
    {
        var fixturePaths = Directory.GetFiles(Path.Combine(root, "fixtures"), "*.json");
        var fixtures = await Task.WhenAll(fixturePaths.Select(
            path => File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)));
        return string.Join(Environment.NewLine, fixtures);
    }

    private static Dictionary<string, string> ReadDirectorySnapshot(string root)
    {
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetRelativePath(root, path),
                File.ReadAllText,
                StringComparer.Ordinal);
    }

    private static void ClearReadOnlyRecursively(string root)
    {
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            File.SetAttributes(path, FileAttributes.Normal);
    }

    private static async Task CreateJunctionAsync(string link, string target)
    {
        Assert.DoesNotContain('"', link);
        Assert.DoesNotContain('"', target);
        using var process = Process.Start(new ProcessStartInfo("cmd.exe")
        {
            Arguments = $"/d /c mklink /J \"{link}\" \"{target}\"",
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("Failed to start mklink.");
        var standardOutput = process.StandardOutput.ReadToEndAsync(
            TestContext.Current.CancellationToken);
        var standardError = process.StandardError.ReadToEndAsync(
            TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(
            process.ExitCode == 0,
            $"mklink failed: {await standardOutput} {await standardError}");
    }

    private static void RemoveKnownExportJunctions(
        string parent,
        string outputDirectory,
        string junctionName)
    {
        var possibleContainers = Directory.Exists(parent)
            ? Directory.GetDirectories(parent, ".contract.*").Append(outputDirectory)
            : [];
        foreach (var container in possibleContainers)
        {
            var junction = Path.Combine(container, junctionName);
            if (Directory.Exists(junction)
                && File.GetAttributes(junction).HasFlag(FileAttributes.ReparsePoint))
            {
                Directory.Delete(junction, recursive: false);
            }
        }
    }

    private sealed record CandidateDefinition(
        string Endpoint,
        string JsonPath,
        decimal Value,
        string Fixture);
}
