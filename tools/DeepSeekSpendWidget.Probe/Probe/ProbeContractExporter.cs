using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class ProbeContractExporter
{
    private const int MaxFixtureBytes = ResponseCapturePolicy.MaxBodyBytes;
    private const int MaxFixtureDepth = 64;
    private const int MaxFixtureNodes = 10_000;
    private const int MaxSafePropertyNameLength = 128;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly SemaphoreSlim ExportGate = new(1, 1);

    private static readonly HashSet<string> AllowedMethods = new(StringComparer.Ordinal)
    {
        "GET",
        "POST",
        "PUT",
        "PATCH",
        "DELETE",
        "HEAD",
        "OPTIONS",
    };

    private static readonly string[] ForbiddenJsonPathFragments =
    [
        "authorization",
        "access_token",
        "refresh_token",
        "cookie",
        "api_key",
        "password",
        "bearer",
        "secret",
    ];

    internal static async Task ExportAsync(
        string outputDirectory,
        IReadOnlyList<ResponseCandidate> candidates,
        IReadOnlyList<MetricAssignment> assignments,
        ProbeVerdict verdict)
    {
        var fullOutputDirectory = NormalizeOutputDirectory(outputDirectory);
        await ExportGate.WaitAsync();
        try
        {
            if (!verdict.SessionRestored || !verdict.PortalNumbersMatched)
            {
                throw new InvalidOperationException(
                    "The probe verdict must confirm session restoration and portal number matching.");
            }

            var metrics = Enum.GetValues<ProbeMetric>();
            if (assignments.Count != metrics.Length
                || assignments.Select(assignment => assignment.Metric).Distinct().Count() != metrics.Length
                || metrics.Any(metric => assignments.All(assignment => assignment.Metric != metric)))
            {
                throw new InvalidOperationException(
                    "All six metrics must be assigned exactly once.");
            }

            foreach (var assignment in assignments)
                EnsureSafeJsonPath(assignment.JsonPath);

            if (candidates.Select(candidate => candidate.Id).Distinct().Count() != candidates.Count)
                throw new InvalidOperationException("Candidate IDs must be unique.");

            var candidatesById = candidates.ToDictionary(candidate => candidate.Id);
            var validatedCandidates = new Dictionary<Guid, ValidatedCandidate>();
            foreach (var candidateId in assignments
                .Select(assignment => assignment.CandidateId)
                .Distinct())
            {
                if (!candidatesById.TryGetValue(candidateId, out var candidate))
                {
                    throw new InvalidOperationException(
                        "Metric assignment must reference exactly one candidate.");
                }
                validatedCandidates.Add(candidateId, ValidateCandidate(candidate));
            }
            var observedValues = new Dictionary<ProbeMetric, decimal>();
            foreach (var assignment in assignments)
            {
                if (!validatedCandidates.TryGetValue(assignment.CandidateId, out var candidate))
                {
                    throw new InvalidOperationException(
                        "Metric assignment must reference exactly one candidate.");
                }
                if (!string.Equals(
                    assignment.EndpointPath,
                    candidate.Source.EndpointPath,
                    StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "Metric assignment endpoint must match its candidate endpoint.");
                }

                if (candidate.Source.Projection.UnsupportedNumericLeaves.Any(leaf =>
                    string.Equals(leaf.JsonPath, assignment.JsonPath, StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException(
                        "Metric assignment cannot reference an unsupported numeric leaf.");
                }

                var matchingLeaves = candidate.Source.Projection.NumericLeaves
                    .Where(leaf => string.Equals(
                        leaf.JsonPath,
                        assignment.JsonPath,
                        StringComparison.Ordinal))
                    .ToArray();
                if (matchingLeaves.Length != 1)
                {
                    throw new InvalidOperationException(
                        "Metric assignment must match exactly one supported numeric leaf.");
                }
                observedValues.Add(assignment.Metric, matchingLeaves[0].Value);
            }

            var inputTokens = observedValues[ProbeMetric.TodayInputTokens];
            var outputTokens = observedValues[ProbeMetric.TodayOutputTokens];
            var totalTokens = observedValues[ProbeMetric.TodayTotalTokens];
            if (inputTokens + outputTokens != totalTokens)
            {
                throw new InvalidOperationException(
                    "Observed Token values must satisfy input + output = total.");
            }

            var orderedAssignments = assignments.OrderBy(assignment => assignment.Metric).ToArray();
            var safeAssignments = orderedAssignments.Select(assignment => new
            {
                metric = assignment.Metric,
                endpoint = validatedCandidates[assignment.CandidateId].Source.EndpointPath,
                jsonPath = assignment.JsonPath,
            }).ToArray();
            var contract = new
            {
                version = 1,
                billingTimeZone = "Asia/Shanghai",
                metrics = safeAssignments,
            };

            var referencedCandidates = orderedAssignments
                .Select(assignment => assignment.CandidateId)
                .Distinct()
                .Select(candidateId => validatedCandidates[candidateId])
                .ToArray();
            var fixtures = referencedCandidates.Select(candidate => new
            {
                endpoint = candidate.Source.EndpointPath,
                method = candidate.Method,
                statusCode = candidate.Source.StatusCode,
                contentType = candidate.ContentType,
                shape = candidate.Shape,
            }).ToArray();
            var safeVerdict = new
            {
                verdict.SessionRestored,
                verdict.PortalNumbersMatched,
                TokenArithmeticMatched = true,
                verdict.ConfirmedAt,
            };

            var renderedExport = new RenderedExport(
                JsonSerializer.Serialize(contract, Options),
                fixtures.Select(fixture => JsonSerializer.Serialize(fixture, Options)).ToArray(),
                JsonSerializer.Serialize(safeVerdict, Options));
            await InstallAtomicallyAsync(fullOutputDirectory, renderedExport);
        }
        finally
        {
            ExportGate.Release();
        }
    }

    private static ValidatedCandidate ValidateCandidate(ResponseCandidate candidate)
    {
        var expandedEndpoint = candidate.EndpointPath.Replace(
            "{id}",
            "3f14a950-72e6-4d32-a202-2d20f0c13f66",
            StringComparison.Ordinal);
        if (!Uri.TryCreate(expandedEndpoint, UriKind.Absolute, out var uri)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !DeepSeekHostPolicy.IsAllowed(uri)
            || !string.Equals(
                DeepSeekHostPolicy.ToSafeEndpoint(uri),
                candidate.EndpointPath,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Candidate endpoint must be a canonical HTTPS DeepSeek endpoint.");
        }

        var method = candidate.Method?.ToUpperInvariant();
        if (method is null || !AllowedMethods.Contains(method))
        {
            throw new InvalidOperationException("Candidate method is unsafe.");
        }

        if (!ResponseCapturePolicy.ShouldReadBody(
                uri,
                candidate.StatusCode,
                candidate.ContentType)
            || !MediaTypeHeaderValue.TryParse(candidate.ContentType, out var parsedContentType)
            || parsedContentType.MediaType is null)
        {
            throw new InvalidOperationException(
                "Candidate response metadata does not satisfy the capture policy.");
        }

        return new ValidatedCandidate(
            candidate,
            method,
            "application/json",
            ValidateAndCloneFixture(candidate.Projection.SanitizedJson));
    }

    private static JsonElement ValidateAndCloneFixture(string sanitizedJson)
    {
        if (sanitizedJson is null
            || Encoding.UTF8.GetByteCount(sanitizedJson) > MaxFixtureBytes)
        {
            throw new InvalidOperationException("Sanitized fixture JSON is invalid.");
        }

        try
        {
            using var document = JsonDocument.Parse(
                sanitizedJson,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = MaxFixtureDepth,
                });
            var nodeCount = 0;
            ValidateFixtureElement(
                document.RootElement,
                insideIdentityCollectionMap: false,
                allowTrue: false,
                depth: 0,
                ref nodeCount);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("Sanitized fixture JSON is invalid.");
        }
    }

    private static void ValidateFixtureElement(
        JsonElement element,
        bool insideIdentityCollectionMap,
        bool allowTrue,
        int depth,
        ref int nodeCount)
    {
        nodeCount++;
        if (nodeCount > MaxFixtureNodes || depth > MaxFixtureDepth)
            throw new InvalidOperationException("Sanitized fixture JSON exceeds safe limits.");

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var propertyNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!propertyNames.Add(property.Name))
                    {
                        throw new InvalidOperationException(
                            "Sanitized fixture JSON contains duplicate properties.");
                    }

                    ValidateFixturePropertyName(property.Name, insideIdentityCollectionMap);
                    var secretMarker = IsStableMarker(property.Name, "redacted_secret");
                    if (secretMarker
                        && (property.Value.ValueKind != JsonValueKind.String
                            || property.Value.GetString() != "<redacted>"))
                    {
                        throw new InvalidOperationException(
                            "Sanitized fixture secret markers must remain redacted.");
                    }

                    var truncatedMarker = IsStableMarker(
                        property.Name,
                        "redacted_truncated");
                    var nextIdentityCollectionMap =
                        property.Value.ValueKind == JsonValueKind.Object
                        && DeepSeekHostPolicy.IsIdentityCollectionSegment(property.Name);
                    ValidateFixtureElement(
                        property.Value,
                        nextIdentityCollectionMap,
                        truncatedMarker,
                        depth + 1,
                        ref nodeCount);
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    ValidateFixtureElement(
                        item,
                        insideIdentityCollectionMap: false,
                        allowTrue: false,
                        depth + 1,
                        ref nodeCount);
                }
                break;

            case JsonValueKind.Number:
                if (!string.Equals(element.GetRawText(), "0", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "Sanitized fixture JSON must not contain observed numeric values.");
                }
                break;

            case JsonValueKind.String:
                if (element.GetString() != "<redacted>")
                {
                    throw new InvalidOperationException(
                        "Sanitized fixture strings must remain redacted.");
                }
                break;

            case JsonValueKind.True:
                if (!allowTrue)
                {
                    throw new InvalidOperationException(
                        "Sanitized fixture booleans must be false.");
                }
                break;

            case JsonValueKind.False:
            case JsonValueKind.Null:
                break;

            default:
                throw new InvalidOperationException("Sanitized fixture JSON is invalid.");
        }
    }

    private static void ValidateFixturePropertyName(
        string propertyName,
        bool insideIdentityCollectionMap)
    {
        if (IsStableMarker(propertyName, "redacted_secret")
            || IsStableMarker(propertyName, "redacted_truncated")
            || IsStableMarker(propertyName, "{id}"))
        {
            return;
        }

        var compactName = string.Concat(propertyName.Where(char.IsLetterOrDigit))
            .ToLowerInvariant();
        if (ForbiddenJsonPathFragments.Any(fragment =>
                compactName.Contains(
                    string.Concat(fragment.Where(char.IsLetterOrDigit)),
                    StringComparison.Ordinal))
            || propertyName.Contains('@')
            || propertyName.Length > MaxSafePropertyNameLength
            || DeepSeekHostPolicy.SanitizeIdentifier(propertyName) != propertyName
            || (insideIdentityCollectionMap && LooksLikeDynamicIdentityKey(propertyName)))
        {
            throw new InvalidOperationException(
                "Sanitized fixture JSON contains an unsafe property name.");
        }
    }

    private static bool LooksLikeDynamicIdentityKey(string propertyName)
    {
        return propertyName.Length is > 0 and <= 16
            && propertyName.All(char.IsAsciiLetterOrDigit)
            && propertyName.Any(char.IsAsciiLetter)
            && propertyName.Any(char.IsAsciiDigit);
    }

    private static bool IsStableMarker(string value, string marker)
    {
        if (value == marker)
            return true;
        if (!value.StartsWith(marker + "_", StringComparison.Ordinal))
            return false;

        var suffix = value[(marker.Length + 1)..];
        return suffix.Length > 0
            && suffix[0] != '0'
            && int.TryParse(suffix, out var number)
            && number >= 2;
    }

    private static void EnsureSafeJsonPath(string jsonPath)
    {
        if (string.IsNullOrEmpty(jsonPath) || jsonPath[0] != '$')
            ThrowUnsafeJsonPath();

        var index = 1;
        var followsIdentityCollection = false;
        while (index < jsonPath.Length)
        {
            if (jsonPath[index] == '.')
            {
                index++;
                var propertyStart = index;
                while (index < jsonPath.Length
                    && jsonPath[index] is not '.' and not '[' and not ']')
                {
                    index++;
                }

                if (index == propertyStart)
                    ThrowUnsafeJsonPath();

                var propertyName = jsonPath[propertyStart..index];
                EnsureSafeJsonPathProperty(propertyName, followsIdentityCollection);
                followsIdentityCollection =
                    DeepSeekHostPolicy.IsIdentityCollectionSegment(propertyName);
                continue;
            }

            if (jsonPath[index] == '[')
            {
                index++;
                var numberStart = index;
                while (index < jsonPath.Length && char.IsAsciiDigit(jsonPath[index]))
                    index++;
                if (index == numberStart
                    || index >= jsonPath.Length
                    || jsonPath[index] != ']')
                {
                    ThrowUnsafeJsonPath();
                }

                var indexText = jsonPath.AsSpan(numberStart, index - numberStart);
                if ((indexText.Length > 1 && indexText[0] == '0')
                    || !int.TryParse(
                        indexText,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var arrayIndex)
                    || arrayIndex >= MaxFixtureNodes)
                {
                    ThrowUnsafeJsonPath();
                }

                index++;
                followsIdentityCollection = false;
                continue;
            }

            ThrowUnsafeJsonPath();
        }
    }

    private static void EnsureSafeJsonPathProperty(
        string propertyName,
        bool followsIdentityCollection)
    {
        var compactName = string.Concat(propertyName.Where(char.IsLetterOrDigit))
            .ToLowerInvariant();
        if (ForbiddenJsonPathFragments.Any(fragment =>
                compactName.Contains(
                    string.Concat(fragment.Where(char.IsLetterOrDigit)),
                    StringComparison.Ordinal))
            || propertyName.Contains('@')
            || propertyName.Length > MaxSafePropertyNameLength
            || propertyName.Any(char.IsControl)
            || DeepSeekHostPolicy.SanitizeIdentifier(propertyName) != propertyName
            || (followsIdentityCollection
                && !DeepSeekHostPolicy.IsStaticIdentityRouteSegment(propertyName)
                && !IsStableMarker(propertyName, "{id}")))
        {
            ThrowUnsafeJsonPath();
        }
    }

    [DoesNotReturn]
    private static void ThrowUnsafeJsonPath()
    {
        throw new InvalidOperationException(
            "Metric assignment contains an unsafe JSON path.");
    }

    private static string NormalizeOutputDirectory(string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException(
                "Output directory must not be null or whitespace.",
                nameof(outputDirectory));
        }

        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        var root = Path.GetPathRoot(fullPath);
        if (root is null
            || string.Equals(
                fullPath,
                Path.TrimEndingDirectorySeparator(root),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The file system root cannot be used as the output directory.",
                nameof(outputDirectory));
        }
        if (File.Exists(fullPath))
        {
            throw new InvalidOperationException(
                "Output directory must not refer to an existing file.");
        }

        return fullPath;
    }

    private static async Task InstallAtomicallyAsync(
        string outputDirectory,
        RenderedExport renderedExport)
    {
        var parentDirectory = Directory.GetParent(outputDirectory)?.FullName
            ?? throw new InvalidOperationException("Output directory must have a parent.");
        var directoryName = Path.GetFileName(outputDirectory);
        var operationId = Guid.NewGuid().ToString("N");
        var stageDirectory = Path.Combine(
            parentDirectory,
            $".{directoryName}.stage-{operationId}");
        var backupDirectory = Path.Combine(
            parentDirectory,
            $".{directoryName}.backup-{operationId}");
        var failedNewDirectory = Path.Combine(
            parentDirectory,
            $".{directoryName}.failed-new-{operationId}");

        if (Directory.Exists(outputDirectory))
            EnsureOutputContainsNoReparsePoints(outputDirectory);

        Directory.CreateDirectory(parentDirectory);
        Directory.CreateDirectory(stageDirectory);
        var oldExportMoved = false;
        try
        {
            var fixturesDirectory = Path.Combine(stageDirectory, "fixtures");
            Directory.CreateDirectory(fixturesDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(stageDirectory, "contract.json"),
                renderedExport.Contract);
            for (var index = 0; index < renderedExport.Fixtures.Count; index++)
            {
                await File.WriteAllTextAsync(
                    Path.Combine(fixturesDirectory, $"response-{index + 1:00}.json"),
                    renderedExport.Fixtures[index]);
            }
            await File.WriteAllTextAsync(
                Path.Combine(stageDirectory, "verdict.json"),
                renderedExport.Verdict);

            try
            {
                if (Directory.Exists(outputDirectory))
                {
                    Directory.Move(outputDirectory, backupDirectory);
                    oldExportMoved = true;
                }

                Directory.Move(stageDirectory, outputDirectory);
            }
            catch (Exception installException)
            {
                try
                {
                    if (oldExportMoved
                        && !Directory.Exists(outputDirectory)
                        && Directory.Exists(backupDirectory))
                    {
                        Directory.Move(backupDirectory, outputDirectory);
                    }
                }
                catch (Exception restoreException)
                {
                    throw new AggregateException(
                        "Export installation and restoration of the previous export both failed.",
                        installException,
                        restoreException);
                }
                throw;
            }

            if (oldExportMoved)
            {
                try
                {
                    DeleteInternalDirectory(backupDirectory);
                }
                catch (Exception cleanupException)
                {
                    try
                    {
                        Directory.Move(outputDirectory, failedNewDirectory);
                        Directory.Move(backupDirectory, outputDirectory);
                    }
                    catch (Exception rollbackException)
                    {
                        throw new AggregateException(
                            "The new export was installed, but backup cleanup and rollback failed.",
                            cleanupException,
                            rollbackException);
                    }

                    TryDeleteInternalDirectory(failedNewDirectory);
                    throw new IOException(
                        "Backup cleanup failed; the previous export was restored.",
                        cleanupException);
                }
            }
        }
        finally
        {
            TryDeleteInternalDirectory(stageDirectory);
        }
    }

    private static void DeleteInternalDirectory(string path)
    {
        var root = new DirectoryInfo(path);
        if (!root.Exists)
            return;

        DeleteInternalDirectory(root);
    }

    private static void DeleteInternalDirectory(DirectoryInfo directory)
    {
        var directoryAttributes = directory.Attributes;
        if (directoryAttributes.HasFlag(FileAttributes.ReparsePoint))
        {
            Directory.Delete(directory.FullName, recursive: false);
            return;
        }

        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            var attributes = entry.Attributes;
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                if (attributes.HasFlag(FileAttributes.Directory))
                    Directory.Delete(entry.FullName, recursive: false);
                else
                    File.Delete(entry.FullName);
                continue;
            }

            if (attributes.HasFlag(FileAttributes.Directory))
            {
                DeleteInternalDirectory(new DirectoryInfo(entry.FullName));
                continue;
            }

            ClearBlockingAttributes(entry.FullName, attributes);
            File.Delete(entry.FullName);
        }

        ClearBlockingAttributes(directory.FullName, directoryAttributes);
        Directory.Delete(directory.FullName, recursive: false);
    }

    private static void EnsureOutputContainsNoReparsePoints(string outputDirectory)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(outputDirectory));
        while (pending.TryPop(out var directory))
        {
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException(
                    "Output directory cannot contain a reparse point.");
            }

            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                var attributes = entry.Attributes;
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new InvalidOperationException(
                        "Output directory cannot contain a reparse point.");
                }
                if (attributes.HasFlag(FileAttributes.Directory))
                    pending.Push(new DirectoryInfo(entry.FullName));
            }
        }
    }

    private static void ClearBlockingAttributes(string path, FileAttributes attributes)
    {
        var safeAttributes = attributes & ~(FileAttributes.ReadOnly | FileAttributes.System);
        if (safeAttributes != attributes)
            File.SetAttributes(path, safeAttributes);
    }

    private static void TryDeleteInternalDirectory(string path)
    {
        try
        {
            DeleteInternalDirectory(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record ValidatedCandidate(
        ResponseCandidate Source,
        string Method,
        string ContentType,
        JsonElement Shape);

    private sealed record RenderedExport(
        string Contract,
        IReadOnlyList<string> Fixtures,
        string Verdict);
}
