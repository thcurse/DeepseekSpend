# DeepSeek WebView2 Feasibility Probe Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a disposable-but-testable WPF probe that proves a persistent WebView2 login can expose the six metrics required by the DeepSeek desktop widget without exporting browser credentials.

**Architecture:** The probe embeds the official DeepSeek platform in a persistent WebView2 profile, observes only HTTPS JSON responses from `deepseek.com` hosts, and keeps numeric values in memory for manual mapping. It exports only endpoint paths, JSON paths, redacted response shapes, and a pass verdict; no Cookie, authorization header, raw response, or personal numeric value is written to disk.

**Tech Stack:** C# 14, .NET 10, WPF, Microsoft Edge WebView2 `1.0.4078.44`, xUnit v3 `3.2.2`, Microsoft.NET.Test.Sdk `18.8.1`

---

## Scope and stop condition

This plan implements only the feasibility gate defined in `docs/superpowers/specs/2026-07-15-deepseek-cost-widget-design.md`. It does not implement the production widget, tray, SQLite, startup registration, or desktop-window placement.

Stop after this plan and write the full MVP implementation plan only when all of these statements are true:

1. WebView2 restores the DeepSeek login after the probe is closed and reopened.
2. Six metrics can be mapped from captured JSON: current balance, today cost, month cost, today input Token, today output Token, and today total Token.
3. The three Token values satisfy `input + output = total` for the observed page state.
4. The displayed numbers match the DeepSeek usage page in the same refresh window.
5. Exported artifacts contain no secret or personal values.

If any condition fails, record only the failure category in the final task and return to design. Do not begin the production project.

## File map

```text
DeepSeekSpendWidget.sln
global.json
Directory.Build.props
tools/
  DeepSeekSpendWidget.Probe/
    DeepSeekSpendWidget.Probe.csproj   # WPF probe and WebView2 dependency
    App.xaml                          # Template startup entry, unchanged
    App.xaml.cs
    MainWindow.xaml                    # Browser, candidate list, assignments, verdict controls
    MainWindow.xaml.cs                 # Probe-only UI orchestration
    Probe/
      DeepSeekHostPolicy.cs            # HTTPS/host allowlist and query removal
      ProbeModels.cs                   # Candidate, numeric leaf, metric, assignment, verdict records
      JsonShapeProjector.cs            # In-memory numeric leaves and value-free fixtures
      ResponseCapturePolicy.cs         # Status/content-type/size filtering
      WebViewProfilePaths.cs           # Dedicated persistent WebView2 directory
      WebView2NetworkObserver.cs       # WebResourceResponseReceived adapter
      ProbeContractExporter.cs         # Validates six mappings and writes redacted artifacts
tests/
  DeepSeekSpendWidget.Probe.Tests/
    DeepSeekSpendWidget.Probe.Tests.csproj
    DeepSeekHostPolicyTests.cs
    JsonShapeProjectorTests.cs
    ResponseCapturePolicyTests.cs
    WebViewProfilePathsTests.cs
    ProbeContractExporterTests.cs
docs/superpowers/contracts/deepseek-web-usage-v1/
  contract.json                        # Generated only after a passing manual run
  verdict.json                         # Boolean evidence and timestamp only
  fixtures/
    response-01.json                   # Value-free JSON shapes for mapped endpoints
```

## Task 1: Install and lock the .NET 10 toolchain

**Files:**
- Create: `global.json`
- Create: `Directory.Build.props`
- Create: `DeepSeekSpendWidget.sln`
- Create: `tools/DeepSeekSpendWidget.Probe/DeepSeekSpendWidget.Probe.csproj`
- Create: `tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj`

- [ ] **Step 1: Install the required SDK**

Run in PowerShell:

```powershell
winget install --id Microsoft.DotNet.SDK.10 --source winget
winget install --id Microsoft.EdgeWebView2Runtime --source winget
dotnet --list-sdks
```

Expected: the list contains a stable `10.0.x` SDK, and WebView2 Runtime is installed or already up to date. If `winget` reports that installation requires elevation, approve the official Microsoft installers and rerun `dotnet --list-sdks`.

- [ ] **Step 2: Lock the repository to .NET 10**

Run:

```powershell
dotnet new globaljson --sdk-version 10.0.100 --roll-forward latestFeature --force
```

Verify `global.json` is exactly:

```json
{
  "sdk": {
    "version": "10.0.100",
    "rollForward": "latestFeature",
    "allowPrerelease": false
  }
}
```

- [ ] **Step 3: Create the solution and projects**

Run:

```powershell
dotnet new sln -n DeepSeekSpendWidget --format sln
dotnet new wpf -n DeepSeekSpendWidget.Probe -o tools/DeepSeekSpendWidget.Probe -f net10.0
dotnet new xunit -n DeepSeekSpendWidget.Probe.Tests -o tests/DeepSeekSpendWidget.Probe.Tests -f net10.0
dotnet sln DeepSeekSpendWidget.sln add tools/DeepSeekSpendWidget.Probe/DeepSeekSpendWidget.Probe.csproj
dotnet sln DeepSeekSpendWidget.sln add tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj
dotnet add tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj reference tools/DeepSeekSpendWidget.Probe/DeepSeekSpendWidget.Probe.csproj
dotnet add tools/DeepSeekSpendWidget.Probe/DeepSeekSpendWidget.Probe.csproj package Microsoft.Web.WebView2 --version 1.0.4078.44
dotnet add tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj package xunit.v3 --version 3.2.2
dotnet add tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj package xunit.runner.visualstudio --version 3.1.5
dotnet add tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj package Microsoft.NET.Test.Sdk --version 18.8.1
```

Expected: both projects are added and package restore succeeds.

- [ ] **Step 4: Add common compiler settings**

Create `Directory.Build.props`:

```xml
<Project>
  <PropertyGroup>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <LangVersion>14.0</LangVersion>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <Deterministic>true</Deterministic>
  </PropertyGroup>
</Project>
```

Set `tools/DeepSeekSpendWidget.Probe/DeepSeekSpendWidget.Probe.csproj` to:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Web.WebView2" Version="1.0.4078.44" />
  </ItemGroup>
</Project>
```

Set `tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj` to:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.8.1" />
    <PackageReference Include="xunit.v3" Version="3.2.2" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5">
      <PrivateAssets>all</PrivateAssets>
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
    </PackageReference>
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\tools\DeepSeekSpendWidget.Probe\DeepSeekSpendWidget.Probe.csproj" />
  </ItemGroup>
</Project>
```

- [ ] **Step 5: Prove the empty solution builds**

Run:

```powershell
dotnet restore DeepSeekSpendWidget.sln
dotnet build DeepSeekSpendWidget.sln -c Debug --no-restore
dotnet test DeepSeekSpendWidget.sln -c Debug --no-build
```

Expected: restore and build succeed; the template test passes.

- [ ] **Step 6: Commit the scaffold**

```powershell
git add global.json Directory.Build.props DeepSeekSpendWidget.sln tools tests
git commit -m "build: scaffold WebView2 feasibility probe"
```

## Task 2: Enforce the DeepSeek HTTPS boundary

**Files:**
- Create: `tools/DeepSeekSpendWidget.Probe/Probe/DeepSeekHostPolicy.cs`
- Create: `tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekHostPolicyTests.cs`
- Delete: `tests/DeepSeekSpendWidget.Probe.Tests/UnitTest1.cs`

- [ ] **Step 1: Write the failing policy tests**

Create `DeepSeekHostPolicyTests.cs`:

```csharp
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
}
```

- [ ] **Step 2: Run the test and verify failure**

Run:

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter DeepSeekHostPolicyTests
```

Expected: FAIL because `DeepSeekHostPolicy` does not exist.

- [ ] **Step 3: Implement the host policy**

Create `DeepSeekHostPolicy.cs`:

```csharp
namespace DeepSeekSpendWidget.Probe.Probe;

internal static class DeepSeekHostPolicy
{
    internal static bool IsAllowed(Uri uri)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(uri.Host, "deepseek.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".deepseek.com", StringComparison.OrdinalIgnoreCase);
    }

    internal static string ToSafeEndpoint(Uri uri)
    {
        if (!IsAllowed(uri))
        {
            throw new ArgumentException("Only HTTPS DeepSeek endpoints are allowed.", nameof(uri));
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.None)
            .Select(SanitizeIdentifier);
        return uri.GetLeftPart(UriPartial.Authority) + string.Join('/', segments);
    }

    internal static string SanitizeIdentifier(string segment)
    {
        if (Guid.TryParse(segment, out _)
            || (segment.Length >= 6 && segment.All(char.IsDigit))
            || (segment.Length >= 20
                && segment.All(character => char.IsLetterOrDigit(character)
                    || character is '-' or '_')))
        {
            return "{id}";
        }

        return segment;
    }
}
```

Add this to `tools/DeepSeekSpendWidget.Probe/Properties/AssemblyInfo.cs` so tests can access internal types:

```csharp
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("DeepSeekSpendWidget.Probe.Tests")]
```

- [ ] **Step 4: Run the policy tests**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter DeepSeekHostPolicyTests
```

Expected: all policy tests PASS.

- [ ] **Step 5: Commit**

```powershell
git add tools/DeepSeekSpendWidget.Probe/Probe/DeepSeekHostPolicy.cs tools/DeepSeekSpendWidget.Probe/Properties/AssemblyInfo.cs tests/DeepSeekSpendWidget.Probe.Tests
git commit -m "test: enforce DeepSeek capture boundary"
```

## Task 3: Project response bodies into safe shapes

**Files:**
- Create: `tools/DeepSeekSpendWidget.Probe/Probe/ProbeModels.cs`
- Create: `tools/DeepSeekSpendWidget.Probe/Probe/JsonShapeProjector.cs`
- Create: `tests/DeepSeekSpendWidget.Probe.Tests/JsonShapeProjectorTests.cs`

- [ ] **Step 1: Write tests for in-memory values and disk-safe shapes**

Create `JsonShapeProjectorTests.cs`:

```csharp
using System.Text.Json;
using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class JsonShapeProjectorTests
{
    [Fact]
    public void Project_keeps_numeric_leaves_in_memory_but_removes_values_from_fixture()
    {
        using var document = JsonDocument.Parse("""
        {
          "access_token": "secret-value",
          "data": {
            "today_cost": 1.38,
            "input_tokens": 92480,
            "output_tokens": 36160,
            "total_tokens": 128640,
            "enabled": true
          }
        }
        """);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.Contains(projection.NumericLeaves, x => x.JsonPath == "$.data.today_cost" && x.Value == 1.38m);
        Assert.Contains(projection.NumericLeaves, x => x.JsonPath == "$.data.total_tokens" && x.Value == 128640m);
        Assert.DoesNotContain("secret-value", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("access_token", projection.SanitizedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("128640", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.Contains("\"redacted_secret\": \"<redacted>\"", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.Contains("\"total_tokens\": 0", projection.SanitizedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_limits_array_shape_to_three_items()
    {
        using var document = JsonDocument.Parse("[1,2,3,4,5]");

        var projection = JsonShapeProjector.Project(document.RootElement);

        using var sanitized = JsonDocument.Parse(projection.SanitizedJson);
        Assert.Equal(3, sanitized.RootElement.GetArrayLength());
        Assert.Equal(5, projection.NumericLeaves.Count);
    }
}
```

- [ ] **Step 2: Run and verify failure**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter JsonShapeProjectorTests
```

Expected: FAIL because the projector and models do not exist.

- [ ] **Step 3: Add the probe models**

Create `ProbeModels.cs`:

```csharp
namespace DeepSeekSpendWidget.Probe.Probe;

internal enum ProbeMetric
{
    CurrentBalance,
    TodayCost,
    MonthCost,
    TodayInputTokens,
    TodayOutputTokens,
    TodayTotalTokens
}

internal sealed record NumericLeaf(string JsonPath, decimal Value)
{
    public string Display => $"{JsonPath} = {Value}";
}

internal sealed record JsonShapeProjection(
    string SanitizedJson,
    IReadOnlyList<NumericLeaf> NumericLeaves);

internal sealed record ResponseCandidate(
    Guid Id,
    string Method,
    string EndpointPath,
    int StatusCode,
    string ContentType,
    DateTimeOffset ObservedAt,
    JsonShapeProjection Projection);

internal sealed record MetricAssignment(
    ProbeMetric Metric,
    Guid CandidateId,
    string EndpointPath,
    string JsonPath);

internal sealed record ProbeVerdict(
    bool SessionRestored,
    bool PortalNumbersMatched,
    DateTimeOffset ConfirmedAt);
```

- [ ] **Step 4: Implement the projector**

Create `JsonShapeProjector.cs`:

```csharp
using System.Text.Json;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class JsonShapeProjector
{
    private const int MaxArrayShapeItems = 3;
    private const int MaxNumericLeaves = 500;

    internal static JsonShapeProjection Project(JsonElement root)
    {
        var leaves = new List<NumericLeaf>();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            WriteSanitized(writer, root, "$", leaves);
        }

        return new JsonShapeProjection(
            System.Text.Encoding.UTF8.GetString(stream.ToArray()),
            leaves);
    }

    private static void WriteSanitized(
        Utf8JsonWriter writer,
        JsonElement element,
        string path,
        List<NumericLeaf> leaves)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    var safeName = SanitizePropertyName(property.Name);
                    writer.WritePropertyName(safeName);
                    if (safeName == "redacted_secret")
                    {
                        writer.WriteStringValue("<redacted>");
                    }
                    else
                    {
                        WriteSanitized(writer, property.Value, path + "." + property.Name, leaves);
                    }
                }
                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (index < MaxArrayShapeItems)
                    {
                        WriteSanitized(writer, item, path + "[" + index + "]", leaves);
                    }
                    else
                    {
                        CollectNumericLeaves(item, path + "[" + index + "]", leaves);
                    }
                    index++;
                }
                writer.WriteEndArray();
                break;

            case JsonValueKind.Number:
                if (leaves.Count < MaxNumericLeaves && element.TryGetDecimal(out var value))
                {
                    leaves.Add(new NumericLeaf(path, value));
                }
                writer.WriteNumberValue(0);
                break;

            case JsonValueKind.String:
                writer.WriteStringValue("<redacted>");
                break;

            case JsonValueKind.True:
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;

            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static void CollectNumericLeaves(JsonElement element, string path, List<NumericLeaf> leaves)
    {
        if (leaves.Count >= MaxNumericLeaves)
        {
            return;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var value))
        {
            leaves.Add(new NumericLeaf(path, value));
            return;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                CollectNumericLeaves(property.Value, path + "." + property.Name, leaves);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
            {
                CollectNumericLeaves(item, path + "[" + index + "]", leaves);
                index++;
            }
        }
    }

    private static string SanitizePropertyName(string propertyName)
    {
        var normalized = propertyName.Replace('-', '_').ToLowerInvariant();
        string[] sensitiveNames =
        [
            "authorization", "access_token", "refresh_token", "cookie",
            "api_key", "password", "bearer", "secret"
        ];
        if (sensitiveNames.Any(name => normalized.Contains(name, StringComparison.Ordinal)))
        {
            return "redacted_secret";
        }

        return DeepSeekHostPolicy.SanitizeIdentifier(propertyName);
    }
}
```

- [ ] **Step 5: Run tests and commit**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter JsonShapeProjectorTests
git add tools/DeepSeekSpendWidget.Probe/Probe tests/DeepSeekSpendWidget.Probe.Tests/JsonShapeProjectorTests.cs
git commit -m "feat: project DeepSeek responses into safe shapes"
```

Expected: tests PASS and the commit succeeds.

## Task 4: Validate capture eligibility before reading response bodies

**Files:**
- Create: `tools/DeepSeekSpendWidget.Probe/Probe/ResponseCapturePolicy.cs`
- Create: `tests/DeepSeekSpendWidget.Probe.Tests/ResponseCapturePolicyTests.cs`

- [ ] **Step 1: Write failing capture-policy tests**

Create `ResponseCapturePolicyTests.cs`:

```csharp
using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class ResponseCapturePolicyTests
{
    [Theory]
    [InlineData("https://platform.deepseek.com/api/usage", 200, "application/json", true)]
    [InlineData("https://platform.deepseek.com/api/usage", 401, "application/json", false)]
    [InlineData("https://platform.deepseek.com/index.html", 200, "text/html", false)]
    [InlineData("https://example.org/api/usage", 200, "application/json", false)]
    public void ShouldReadBody_filters_before_content_access(
        string uri,
        int status,
        string contentType,
        bool expected)
    {
        Assert.Equal(
            expected,
            ResponseCapturePolicy.ShouldReadBody(new Uri(uri), status, contentType));
    }
}
```

- [ ] **Step 2: Run and verify failure**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter ResponseCapturePolicyTests
```

Expected: FAIL because `ResponseCapturePolicy` is missing.

- [ ] **Step 3: Implement the capture policy**

Create `ResponseCapturePolicy.cs`:

```csharp
namespace DeepSeekSpendWidget.Probe.Probe;

internal static class ResponseCapturePolicy
{
    internal const int MaxBodyBytes = 2_000_000;

    internal static bool ShouldReadBody(Uri uri, int statusCode, string? contentType)
    {
        return DeepSeekHostPolicy.IsAllowed(uri)
            && statusCode is >= 200 and < 300
            && contentType is not null
            && (contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase)
                || contentType.Contains("+json", StringComparison.OrdinalIgnoreCase));
    }
}
```

- [ ] **Step 4: Run tests and commit**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter ResponseCapturePolicyTests
git add tools/DeepSeekSpendWidget.Probe/Probe/ResponseCapturePolicy.cs tests/DeepSeekSpendWidget.Probe.Tests/ResponseCapturePolicyTests.cs
git commit -m "test: filter probe response capture"
```

Expected: tests PASS.

## Task 5: Persist only the isolated WebView2 profile path

**Files:**
- Create: `tools/DeepSeekSpendWidget.Probe/Probe/WebViewProfilePaths.cs`
- Create: `tests/DeepSeekSpendWidget.Probe.Tests/WebViewProfilePathsTests.cs`

- [ ] **Step 1: Write the failing path test**

Create `WebViewProfilePathsTests.cs`:

```csharp
using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class WebViewProfilePathsTests
{
    [Fact]
    public void GetUserDataFolder_stays_under_supplied_local_app_data()
    {
        var result = WebViewProfilePaths.GetUserDataFolder(@"C:\Users\tester\AppData\Local");

        Assert.Equal(
            @"C:\Users\tester\AppData\Local\DeepSeekSpendWidget\Probe\WebView2",
            result);
    }
}
```

- [ ] **Step 2: Run and verify failure**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter WebViewProfilePathsTests
```

Expected: FAIL because `WebViewProfilePaths` does not exist.

- [ ] **Step 3: Implement the path helper**

Create `WebViewProfilePaths.cs`:

```csharp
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
```

- [ ] **Step 4: Run tests and commit**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter WebViewProfilePathsTests
git add tools/DeepSeekSpendWidget.Probe/Probe/WebViewProfilePaths.cs tests/DeepSeekSpendWidget.Probe.Tests/WebViewProfilePathsTests.cs
git commit -m "feat: isolate persistent WebView2 profile"
```

Expected: tests PASS.

## Task 6: Observe allowed JSON responses without headers or cookies

**Files:**
- Create: `tools/DeepSeekSpendWidget.Probe/Probe/WebView2NetworkObserver.cs`

- [ ] **Step 1: Implement the observer around the tested policies**

Create `WebView2NetworkObserver.cs`:

```csharp
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace DeepSeekSpendWidget.Probe.Probe;

internal sealed class WebView2NetworkObserver : IDisposable
{
    private readonly CoreWebView2 _webView;
    private bool _capturing;
    private bool _disposed;

    internal WebView2NetworkObserver(CoreWebView2 webView)
    {
        _webView = webView;
        _webView.WebResourceResponseReceived += OnResponseReceived;
    }

    internal event EventHandler<ResponseCandidate>? CandidateCaptured;

    internal void Start() => _capturing = true;

    internal void Stop() => _capturing = false;

    private async void OnResponseReceived(
        object? sender,
        CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (!_capturing || !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri))
        {
            return;
        }

        var contentType = TryGetHeader(args.Response.Headers, "Content-Type");
        if (!ResponseCapturePolicy.ShouldReadBody(uri, args.Response.StatusCode, contentType))
        {
            return;
        }

        try
        {
            await using var source = await args.Response.GetContentAsync();
            await using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            while (true)
            {
                var read = await source.ReadAsync(chunk);
                if (read == 0)
                {
                    break;
                }

                if (buffer.Length + read > ResponseCapturePolicy.MaxBodyBytes)
                {
                    return;
                }

                await buffer.WriteAsync(chunk.AsMemory(0, read));
            }

            buffer.Position = 0;
            using var document = await JsonDocument.ParseAsync(buffer);
            var projection = JsonShapeProjector.Project(document.RootElement);
            var candidate = new ResponseCandidate(
                Guid.NewGuid(),
                args.Request.Method,
                DeepSeekHostPolicy.ToSafeEndpoint(uri),
                args.Response.StatusCode,
                contentType ?? "application/json",
                DateTimeOffset.UtcNow,
                projection);

            CandidateCaptured?.Invoke(this, candidate);
        }
        catch (JsonException)
        {
            // A response labeled JSON but containing invalid JSON is not a contract candidate.
        }
        catch (IOException)
        {
            // Navigation can dispose response streams; the next refresh can be captured.
        }
    }

    private static string? TryGetHeader(CoreWebView2HttpResponseHeaders headers, string name)
    {
        return headers.Contains(name) ? headers.GetHeader(name) : null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _webView.WebResourceResponseReceived -= OnResponseReceived;
        _disposed = true;
    }
}
```

The comments above are narrow explanations of intentionally ignored transient failures. Do not log request headers, response headers, query strings, or response bodies.

- [ ] **Step 2: Build and run all automated tests**

```powershell
dotnet build DeepSeekSpendWidget.sln -c Debug
dotnet test DeepSeekSpendWidget.sln -c Debug --no-build
```

Expected: build succeeds with zero warnings and all tests PASS.

- [ ] **Step 3: Commit**

```powershell
git add tools/DeepSeekSpendWidget.Probe/Probe/WebView2NetworkObserver.cs
git commit -m "feat: observe safe DeepSeek JSON candidates"
```

## Task 7: Validate metric assignments and export value-free contracts

**Files:**
- Create: `tools/DeepSeekSpendWidget.Probe/Probe/ProbeContractExporter.cs`
- Create: `tests/DeepSeekSpendWidget.Probe.Tests/ProbeContractExporterTests.cs`

- [ ] **Step 1: Write failing exporter tests**

Create `ProbeContractExporterTests.cs` with helpers that build six assignments from six fake candidates. The test must cover both successful export and rejection of inconsistent Token totals:

```csharp
using System.Text.Json;
using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class ProbeContractExporterTests
{
    [Fact]
    public async Task ExportAsync_writes_only_safe_paths_and_zeroed_fixtures()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var candidates = CreateCandidates(92_480m, 36_160m, 128_640m);
        var assignments = CreateAssignments(candidates);
        var verdict = new ProbeVerdict(true, true, DateTimeOffset.Parse("2026-07-15T12:00:00Z"));

        await ProbeContractExporter.ExportAsync(root, candidates, assignments, verdict);

        var contract = await File.ReadAllTextAsync(Path.Combine(root, "contract.json"));
        var fixtures = string.Join(
            "\n",
            Directory.GetFiles(Path.Combine(root, "fixtures"))
                .Select(File.ReadAllText));

        Assert.Contains("TodayTotalTokens", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("128640", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("128640", fixtures, StringComparison.Ordinal);
        Assert.Contains("\"total_tokens\": 0", fixtures, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportAsync_rejects_inconsistent_token_totals()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var candidates = CreateCandidates(10m, 20m, 31m);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProbeContractExporter.ExportAsync(
                root,
                candidates,
                CreateAssignments(candidates),
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

        Assert.Contains("input + output", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportAsync_rejects_identifier_inside_exported_json_path()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var candidates = CreateCandidates(92_480m, 36_160m, 128_640m).ToArray();
        var assignments = CreateAssignments(candidates).ToArray();
        assignments[0] = assignments[0] with
        {
            JsonPath = "$.accounts.3f14a950-72e6-4d32-a202-2d20f0c13f66.balance"
        };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProbeContractExporter.ExportAsync(
                root,
                candidates,
                assignments,
                new ProbeVerdict(true, true, DateTimeOffset.UtcNow)));

        Assert.Contains("unsafe JSON path", exception.Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<ResponseCandidate> CreateCandidates(
        decimal input,
        decimal output,
        decimal total)
    {
        return
        [
            Candidate("https://platform.deepseek.com/api/balance", "$.balance", 86.42m, "{\"balance\":0}"),
            Candidate("https://platform.deepseek.com/api/cost", "$.today", 1.38m, "{\"today\":0,\"month\":0}"),
            Candidate("https://platform.deepseek.com/api/cost", "$.month", 26.75m, "{\"today\":0,\"month\":0}"),
            Candidate("https://platform.deepseek.com/api/tokens", "$.input_tokens", input, "{\"input_tokens\":0,\"output_tokens\":0,\"total_tokens\":0}"),
            Candidate("https://platform.deepseek.com/api/tokens", "$.output_tokens", output, "{\"input_tokens\":0,\"output_tokens\":0,\"total_tokens\":0}"),
            Candidate("https://platform.deepseek.com/api/tokens", "$.total_tokens", total, "{\"input_tokens\":0,\"output_tokens\":0,\"total_tokens\":0}")
        ];
    }

    private static ResponseCandidate Candidate(
        string endpoint,
        string path,
        decimal value,
        string fixture)
    {
        return new ResponseCandidate(
            Guid.NewGuid(), "GET", endpoint, 200, "application/json",
            DateTimeOffset.UtcNow,
            new JsonShapeProjection(fixture, [new NumericLeaf(path, value)]));
    }

    private static IReadOnlyList<MetricAssignment> CreateAssignments(
        IReadOnlyList<ResponseCandidate> candidates)
    {
        var metrics = Enum.GetValues<ProbeMetric>();
        return metrics.Select((metric, index) => new MetricAssignment(
            metric,
            candidates[index].Id,
            candidates[index].EndpointPath,
            candidates[index].Projection.NumericLeaves[0].JsonPath)).ToArray();
    }
}
```

- [ ] **Step 2: Run and verify failure**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter ProbeContractExporterTests
```

Expected: FAIL because `ProbeContractExporter` does not exist.

- [ ] **Step 3: Implement strict export validation**

Create `ProbeContractExporter.cs`:

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class ProbeContractExporter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static async Task ExportAsync(
        string outputDirectory,
        IReadOnlyList<ResponseCandidate> candidates,
        IReadOnlyList<MetricAssignment> assignments,
        ProbeVerdict verdict)
    {
        if (!verdict.SessionRestored || !verdict.PortalNumbersMatched)
        {
            throw new InvalidOperationException("Both manual verdict checks must pass.");
        }

        var byMetric = assignments.ToDictionary(x => x.Metric);
        var required = Enum.GetValues<ProbeMetric>();
        if (byMetric.Count != required.Length || required.Any(x => !byMetric.ContainsKey(x)))
        {
            throw new InvalidOperationException("All six metrics must be assigned exactly once.");
        }

        decimal ValueOf(ProbeMetric metric)
        {
            var assignment = byMetric[metric];
            var candidate = candidates.Single(x => x.Id == assignment.CandidateId);
            return candidate.Projection.NumericLeaves
                .Single(x => x.JsonPath == assignment.JsonPath).Value;
        }

        if (ValueOf(ProbeMetric.TodayInputTokens) + ValueOf(ProbeMetric.TodayOutputTokens)
            != ValueOf(ProbeMetric.TodayTotalTokens))
        {
            throw new InvalidOperationException("Observed Token values must satisfy input + output = total.");
        }

        foreach (var assignment in assignments)
        {
            EnsureSafeJsonPath(assignment.JsonPath);
        }

        Directory.CreateDirectory(outputDirectory);
        var fixtureDirectory = Path.Combine(outputDirectory, "fixtures");
        Directory.CreateDirectory(fixtureDirectory);

        var safeAssignments = assignments
            .OrderBy(x => x.Metric)
            .Select(x => new { metric = x.Metric, endpoint = x.EndpointPath, jsonPath = x.JsonPath })
            .ToArray();
        var contract = new
        {
            version = 1,
            billingTimeZone = "Asia/Shanghai",
            metrics = safeAssignments
        };
        await File.WriteAllTextAsync(
            Path.Combine(outputDirectory, "contract.json"),
            JsonSerializer.Serialize(contract, Options));

        var referenced = assignments.Select(x => x.CandidateId).Distinct().ToArray();
        for (var index = 0; index < referenced.Length; index++)
        {
            var candidate = candidates.Single(x => x.Id == referenced[index]);
            var fixture = new
            {
                endpoint = candidate.EndpointPath,
                method = candidate.Method,
                statusCode = candidate.StatusCode,
                contentType = candidate.ContentType,
                shape = JsonSerializer.Deserialize<JsonElement>(candidate.Projection.SanitizedJson)
            };
            await File.WriteAllTextAsync(
                Path.Combine(fixtureDirectory, $"response-{index + 1:00}.json"),
                JsonSerializer.Serialize(fixture, Options));
        }

        var safeVerdict = new
        {
            verdict.SessionRestored,
            verdict.PortalNumbersMatched,
            TokenArithmeticMatched = true,
            verdict.ConfirmedAt
        };
        await File.WriteAllTextAsync(
            Path.Combine(outputDirectory, "verdict.json"),
            JsonSerializer.Serialize(safeVerdict, Options));
    }

    private static void EnsureSafeJsonPath(string jsonPath)
    {
        string[] forbidden =
        [
            "authorization", "access_token", "refresh_token", "cookie",
            "api_key", "password", "bearer", "secret"
        ];
        var normalized = jsonPath.Replace('-', '_').ToLowerInvariant();
        var segments = jsonPath.Split(['.', '[', ']'], StringSplitOptions.RemoveEmptyEntries);
        if (forbidden.Any(normalized.Contains)
            || segments.Any(segment => DeepSeekHostPolicy.SanitizeIdentifier(segment) != segment))
        {
            throw new InvalidOperationException("Metric assignment contains an unsafe JSON path.");
        }
    }
}
```

- [ ] **Step 4: Run tests and commit**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --filter ProbeContractExporterTests
git add tools/DeepSeekSpendWidget.Probe/Probe/ProbeContractExporter.cs tests/DeepSeekSpendWidget.Probe.Tests/ProbeContractExporterTests.cs
git commit -m "feat: export value-free DeepSeek contracts"
```

Expected: tests PASS.

## Task 8: Build the interactive WebView2 probe window

**Files:**
- Modify: `tools/DeepSeekSpendWidget.Probe/MainWindow.xaml`
- Modify: `tools/DeepSeekSpendWidget.Probe/MainWindow.xaml.cs`

- [ ] **Step 1: Replace the generated window with the probe layout**

Set `MainWindow.xaml` to a two-column window. The browser stays on the left; capture controls, candidates, numeric leaves, metric assignment, and verdict controls stay on the right:

```xml
<Window x:Class="DeepSeekSpendWidget.Probe.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:wv2="clr-namespace:Microsoft.Web.WebView2.Wpf;assembly=Microsoft.Web.WebView2.Wpf"
        Title="DeepSeek WebView2 Feasibility Probe"
        Width="1400" Height="860" MinWidth="1100" MinHeight="700">
  <Grid Margin="12">
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width="2*" />
      <ColumnDefinition Width="12" />
      <ColumnDefinition Width="*" />
    </Grid.ColumnDefinitions>

    <Grid Grid.Column="0">
      <Grid.RowDefinitions>
        <RowDefinition Height="Auto" />
        <RowDefinition Height="8" />
        <RowDefinition Height="*" />
      </Grid.RowDefinitions>
      <DockPanel>
        <Button x:Name="HomeButton" Content="打开 DeepSeek 平台" Padding="12,6" Click="HomeButton_Click" />
        <TextBlock x:Name="BrowserStatus" Margin="12,0" VerticalAlignment="Center" Text="正在初始化 WebView2…" />
      </DockPanel>
      <wv2:WebView2 x:Name="Browser" Grid.Row="2" />
    </Grid>

    <ScrollViewer Grid.Column="2" VerticalScrollBarVisibility="Auto">
      <StackPanel>
        <TextBlock FontSize="20" FontWeight="SemiBold" Text="安全响应探针" />
        <TextBlock Margin="0,6,0,12" TextWrapping="Wrap"
                   Text="登录后从官方页面进入用量信息。开始捕获只读取 DeepSeek HTTPS JSON 响应，不读取请求头或 Cookie。" />

        <WrapPanel Margin="0,0,0,10">
          <Button x:Name="StartButton" Content="开始捕获" Padding="12,6" Click="StartButton_Click" IsEnabled="False" />
          <Button x:Name="StopButton" Content="停止捕获" Padding="12,6" Margin="8,0,0,0" Click="StopButton_Click" IsEnabled="False" />
        </WrapPanel>

        <TextBlock FontWeight="SemiBold" Text="JSON 候选响应" />
        <ListBox x:Name="CandidateList" Height="150" Margin="0,6,0,12"
                 DisplayMemberPath="EndpointPath" SelectionChanged="CandidateList_SelectionChanged" />

        <TextBlock FontWeight="SemiBold" Text="内存中的数值路径（不会导出数值）" />
        <ListBox x:Name="NumericLeafList" Height="190" Margin="0,6,0,12" DisplayMemberPath="Display" />

        <TextBlock FontWeight="SemiBold" Text="把选中路径分配给指标" />
        <DockPanel Margin="0,6,0,12">
          <ComboBox x:Name="MetricCombo" Width="200" />
          <Button Content="分配" Padding="12,6" Margin="8,0,0,0" Click="AssignButton_Click" />
        </DockPanel>
        <TextBox x:Name="AssignmentSummary" Height="130" IsReadOnly="True"
                 TextWrapping="Wrap" VerticalScrollBarVisibility="Auto" />

        <CheckBox x:Name="SessionRestoredCheck" Margin="0,14,0,6"
                  Content="关闭并重开探针后，DeepSeek 登录态已恢复" />
        <CheckBox x:Name="PortalMatchedCheck" Margin="0,0,0,12"
                  Content="六项数值与 DeepSeek 页面同一时间窗口一致" />
        <Button Content="验证并导出脱敏契约" Padding="12,8" Click="ExportButton_Click" />
        <TextBlock x:Name="ExportStatus" Margin="0,10,0,0" TextWrapping="Wrap" />
      </StackPanel>
    </ScrollViewer>
  </Grid>
</Window>
```

- [ ] **Step 2: Initialize the persistent WebView2 environment and observer**

Implement `MainWindow.xaml.cs` with these members and handlers. The export location is repository-relative and contains only artifacts already validated by `ProbeContractExporter`:

```csharp
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using DeepSeekSpendWidget.Probe.Probe;
using Microsoft.Web.WebView2.Core;

namespace DeepSeekSpendWidget.Probe;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ResponseCandidate> _candidates = [];
    private readonly Dictionary<ProbeMetric, MetricAssignment> _assignments = [];
    private WebView2NetworkObserver? _observer;

    public MainWindow()
    {
        InitializeComponent();
        CandidateList.ItemsSource = _candidates;
        MetricCombo.ItemsSource = Enum.GetValues<ProbeMetric>();
        MetricCombo.SelectedIndex = 0;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(
                userDataFolder: WebViewProfilePaths.GetCurrentUserDataFolder());
            await Browser.EnsureCoreWebView2Async(environment);
            Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _observer = new WebView2NetworkObserver(Browser.CoreWebView2);
            _observer.CandidateCaptured += OnCandidateCaptured;
            BrowserStatus.Text = "WebView2 已就绪；请登录并打开用量信息页面。";
            StartButton.IsEnabled = true;
            Browser.Source = new Uri("https://platform.deepseek.com/");
        }
        catch (Exception exception)
        {
            BrowserStatus.Text = "WebView2 初始化失败：" + exception.Message;
        }
    }

    private void OnCandidateCaptured(object? sender, ResponseCandidate candidate)
    {
        Dispatcher.Invoke(() => _candidates.Add(candidate));
    }

    private void HomeButton_Click(object sender, RoutedEventArgs e)
    {
        Browser.Source = new Uri("https://platform.deepseek.com/");
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        _candidates.Clear();
        _assignments.Clear();
        UpdateAssignmentSummary();
        _observer?.Start();
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        BrowserStatus.Text = "正在捕获允许范围内的 JSON 响应。";
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        _observer?.Stop();
        StartButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        BrowserStatus.Text = $"捕获已停止，共 {_candidates.Count} 个候选响应。";
    }

    private void CandidateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        NumericLeafList.ItemsSource =
            (CandidateList.SelectedItem as ResponseCandidate)?.Projection.NumericLeaves;
    }

    private void AssignButton_Click(object sender, RoutedEventArgs e)
    {
        if (MetricCombo.SelectedItem is not ProbeMetric metric
            || CandidateList.SelectedItem is not ResponseCandidate candidate
            || NumericLeafList.SelectedItem is not NumericLeaf leaf)
        {
            MessageBox.Show("请依次选择指标、候选响应和数值路径。", "无法分配");
            return;
        }

        _assignments[metric] = new MetricAssignment(
            metric, candidate.Id, candidate.EndpointPath, leaf.JsonPath);
        UpdateAssignmentSummary();
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var output = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..", "..",
                "docs", "superpowers", "contracts", "deepseek-web-usage-v1"));
            var verdict = new ProbeVerdict(
                SessionRestoredCheck.IsChecked == true,
                PortalMatchedCheck.IsChecked == true,
                DateTimeOffset.UtcNow);
            await ProbeContractExporter.ExportAsync(
                output, _candidates, _assignments.Values.ToArray(), verdict);
            ExportStatus.Text = "通过。脱敏契约已写入：" + output;
        }
        catch (Exception exception)
        {
            ExportStatus.Text = "未通过：" + exception.Message;
        }
    }

    private void UpdateAssignmentSummary()
    {
        AssignmentSummary.Text = string.Join(
            Environment.NewLine,
            _assignments.OrderBy(x => x.Key)
                .Select(x => $"{x.Key}: {x.Value.EndpointPath} {x.Value.JsonPath}"));
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_observer is not null)
        {
            _observer.CandidateCaptured -= OnCandidateCaptured;
            _observer.Dispose();
        }
    }
}
```

- [ ] **Step 3: Build the WPF probe**

```powershell
dotnet build tools/DeepSeekSpendWidget.Probe/DeepSeekSpendWidget.Probe.csproj -c Debug
```

Expected: build succeeds with zero warnings.

- [ ] **Step 4: Run the automated suite**

```powershell
dotnet test DeepSeekSpendWidget.sln -c Debug --no-build
```

Expected: all tests PASS.

- [ ] **Step 5: Commit the probe UI**

```powershell
git add tools/DeepSeekSpendWidget.Probe/MainWindow.xaml tools/DeepSeekSpendWidget.Probe/MainWindow.xaml.cs
git commit -m "feat: add interactive WebView2 contract probe"
```

## Task 9: Perform the two-run manual feasibility check

**Files:**
- Generate: `docs/superpowers/contracts/deepseek-web-usage-v1/contract.json`
- Generate: `docs/superpowers/contracts/deepseek-web-usage-v1/verdict.json`
- Generate: `docs/superpowers/contracts/deepseek-web-usage-v1/fixtures/response-*.json`

- [ ] **Step 1: Run once to establish the WebView2 session**

```powershell
dotnet run --project tools/DeepSeekSpendWidget.Probe/DeepSeekSpendWidget.Probe.csproj
```

In the probe window, sign in only on `https://platform.deepseek.com/`. Do not paste an API Key into the probe. After the usage page is accessible, close the probe without clearing its profile.

Expected: the process exits normally and the dedicated profile exists under `%LOCALAPPDATA%\DeepSeekSpendWidget\Probe\WebView2`.

- [ ] **Step 2: Run again and verify session restoration**

Run the same `dotnet run` command. Confirm the platform is already signed in, then check “关闭并重开探针后，DeepSeek 登录态已恢复”.

Expected: no login form is required on the second run.

- [ ] **Step 3: Capture the usage-page refresh**

Click “开始捕获”, navigate through the official UI to the usage information page, change the visible date filter or use the page refresh action once, then click “停止捕获”.

Expected: at least one JSON candidate appears. Only `https://*.deepseek.com/...` endpoints without query strings are displayed.

- [ ] **Step 4: Map and manually compare all six metrics**

For each metric in the combo box, select the candidate and numeric JSON path whose in-memory value matches the official page, then click “分配”. Complete all six metrics. Check “六项数值与 DeepSeek 页面同一时间窗口一致” only after comparison.

Expected: the assignment summary contains exactly six metric names and no query strings.

- [ ] **Step 5: Export the contract**

Click “验证并导出脱敏契约”.

Expected: the UI reports success and creates `contract.json`, `verdict.json`, and one or more fixture files. Export fails if either manual check is false, a metric is missing, or Token arithmetic is inconsistent.

- [ ] **Step 6: Scan exported artifacts for unsafe values**

Close the probe, then run:

```powershell
rg -n -i "authorization|access[_-]?token|refresh[_-]?token|cookie|api[_-]?key|password|bearer" docs/superpowers/contracts/deepseek-web-usage-v1
rg -n "[?&][A-Za-z0-9_-]+=" docs/superpowers/contracts/deepseek-web-usage-v1
```

Expected: both commands produce no output. Open each fixture and confirm strings are `<redacted>`, numbers are `0`, and booleans are `false`.

- [ ] **Step 7: Run final verification**

```powershell
dotnet build DeepSeekSpendWidget.sln -c Release
dotnet test DeepSeekSpendWidget.sln -c Release --no-build
git status --short
```

Expected: build and tests pass. Git status shows only the newly generated contract directory.

- [ ] **Step 8: Commit passing evidence**

```powershell
git add docs/superpowers/contracts/deepseek-web-usage-v1
git commit -m "docs: record passing DeepSeek web usage contract"
```

Expected: the commit contains only `contract.json`, `verdict.json`, and value-free fixtures.

## Task 10: Gate the full MVP plan

**Files:**
- Read: `docs/superpowers/contracts/deepseek-web-usage-v1/contract.json`
- Read: `docs/superpowers/contracts/deepseek-web-usage-v1/verdict.json`
- Read: `docs/superpowers/contracts/deepseek-web-usage-v1/fixtures/response-*.json`

- [ ] **Step 1: Confirm the passing verdict mechanically**

Run:

```powershell
$verdict = Get-Content -Raw 'docs\superpowers\contracts\deepseek-web-usage-v1\verdict.json' | ConvertFrom-Json
if (-not ($verdict.SessionRestored -and $verdict.PortalNumbersMatched -and $verdict.TokenArithmeticMatched)) { throw 'Feasibility gate failed.' }
$contract = Get-Content -Raw 'docs\superpowers\contracts\deepseek-web-usage-v1\contract.json' | ConvertFrom-Json
if ($contract.metrics.Count -ne 6) { throw 'Contract does not contain six metrics.' }
'FEASIBILITY_GATE_PASS'
```

Expected: `FEASIBILITY_GATE_PASS`.

- [ ] **Step 2: Stop at the plan boundary**

Do not add production widget files in this plan. Use the generated endpoint and JSON-path contract to write a separate full MVP implementation plan covering the production adapter, normalizer, SQLite cache, WPF widget, tray, autostart, desktop layer, failures, packaging, and Windows acceptance tests.
