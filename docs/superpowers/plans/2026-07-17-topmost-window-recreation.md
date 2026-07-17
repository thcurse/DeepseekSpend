# Topmost Window Recreation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Prevent the transparent widget from disappearing when switching between desktop and always-on-top modes.

**Architecture:** A `WidgetWindow` HWND is created for exactly one placement mode. `App` replaces the window when the mode changes while retaining the shared view model and settings; `DesktopWindowPlacementService` enforces that a live placement instance cannot cross modes.

**Tech Stack:** C# 14, .NET 10, WPF, Win32 `WorkerW`, xUnit

---

### Task 1: Lock placement invariants with failing tests

**Files:**
- Modify: `tests/DeepSeekSpendWidget.Tests/DesktopWindowPlacementServiceTests.cs`

- [ ] Change the initial-topmost test to expect no `SetParent` call and add a test that a desktop placement cannot be changed to topmost on the same service instance.
- [ ] Run `dotnet test tests/DeepSeekSpendWidget.Tests/DeepSeekSpendWidget.Tests.csproj -c Release --filter FullyQualifiedName~DesktopWindowPlacementServiceTests` and confirm both tests fail for the expected parent-transition behavior.
- [ ] Commit the red tests with `git commit -m "test: reproduce disappearing topmost widget"`.

### Task 2: Enforce one placement mode per HWND

**Files:**
- Modify: `src/DeepSeekSpendWidget/Services/DesktopWindowPlacementService.cs`
- Test: `tests/DeepSeekSpendWidget.Tests/DesktopWindowPlacementServiceTests.cs`

- [ ] Make the first topmost `Apply` set only `Topmost=true`; do not call `SetParent` when no desktop parent was previously applied.
- [ ] Throw `InvalidOperationException` before any native call when `Apply` requests a mode different from the mode already applied to the service.
- [ ] Update disposal tests so desktop disposal may detach only for teardown and topmost disposal only clears `Topmost`.
- [ ] Run the focused placement tests and confirm they pass.

### Task 3: Replace the WPF window on mode changes

**Files:**
- Modify: `src/DeepSeekSpendWidget/App.xaml.cs`

- [ ] Extract creation into `CreateWidgetWindow(bool isTopmost)` so it constructs the window, attaches existing handlers, ensures the HWND, creates the placement service, applies exactly one mode, restores position, assigns `MainWindow`, and respects `IsVisible`.
- [ ] Extract teardown into `DestroyWidgetWindow()` so it stores the current position, detaches all window and placement events, disposes placement, closes the old window, and clears references.
- [ ] Change `ChangeTopmostAsync` to destroy and recreate only when the requested mode differs, then persist the new setting and refresh tray checks.
- [ ] Keep visibility toggling and Explorer/display invalidation on the current same-mode window.
- [ ] Run all production tests with `dotnet test tests/DeepSeekSpendWidget.Tests/DeepSeekSpendWidget.Tests.csproj -c Release`.

### Task 4: Verify, publish, and accept the real transition

**Files:**
- Generated: `artifacts/publish/win-x64/**`

- [ ] Run `dotnet test DeepSeekSpendWidget.sln -c Release --no-restore` and require 289 passing tests with zero failures.
- [ ] Run `scripts/publish.ps1`.
- [ ] Start the published executable with the existing production WebView2 profile and verify real data reaches `已更新`.
- [ ] Toggle always-on-top on and off through the tray; capture screen evidence after each transition and verify the widget remains rendered at its saved position.
- [ ] Verify a second process exits and the autostart registry points to the final main artifact.
- [ ] Commit implementation with `git commit -m "fix: recreate widget across placement modes"`, fast-forward `main`, publish from the main checkout, and restart the final artifact.
