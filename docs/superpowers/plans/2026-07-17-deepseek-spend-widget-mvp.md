# DeepSeek Spend Widget MVP Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Turn the verified DeepSeek WebView2 probe into a personal Windows x64 tray application with a compact desktop widget, persistent login, automatic usage refresh, local cache, autostart, and safe failure behavior.

**Architecture:** A new production WPF executable owns the widget, tray icon, single-instance lifetime, hidden WebView2 session window, refresh coordinator, and SQLite store. The already-tested response policies, projector, observer, and DeepSeek aggregation adapter are linked into the production assembly so the probe remains available and there is only one copy of the sensitive parsing logic. UI receives immutable snapshots only after a complete successful refresh.

**Tech Stack:** C# / .NET 10, WPF, WebView2, Windows Forms `NotifyIcon`, Microsoft.Data.Sqlite, CommunityToolkit.Mvvm, xUnit, Win32 desktop-window placement.

---

## File map

- `src/DeepSeekSpendWidget/DeepSeekSpendWidget.csproj`: production x64 WPF executable and linked adapter sources.
- `src/DeepSeekSpendWidget/App.xaml(.cs)`: single-instance application lifetime and composition root.
- `src/DeepSeekSpendWidget/Models/WidgetSnapshot.cs`: validated immutable display/cache model and refresh state.
- `src/DeepSeekSpendWidget/Storage/LocalStore.cs`: SQLite schema, cached snapshot, and settings.
- `src/DeepSeekSpendWidget/Services/DeepSeekSessionService.cs`: persistent WebView2 window, login UI, allowed-response capture, refresh.
- `src/DeepSeekSpendWidget/Services/RefreshCoordinator.cs`: single-flight refresh, one-minute schedule, retry backoff, stale/login states.
- `src/DeepSeekSpendWidget/Services/AutostartService.cs`: current-user Run-key integration.
- `src/DeepSeekSpendWidget/Services/DesktopWindowPlacementService.cs`: desktop-layer/topmost mode and visible-area recovery.
- `src/DeepSeekSpendWidget/Services/TrayController.cs`: tray menu and application commands.
- `src/DeepSeekSpendWidget/ViewModels/WidgetViewModel.cs`: atomic UI snapshot and status projection.
- `src/DeepSeekSpendWidget/WidgetWindow.xaml(.cs)`: compact four-column widget, floating Token popup, dragging.
- `src/DeepSeekSpendWidget/LoginWindow.xaml(.cs)`: official DeepSeek login/usage page hosted in WebView2.
- `tests/DeepSeekSpendWidget.Tests/*`: domain, persistence, retry, and privacy tests.

## Task 1: Production scaffold and immutable domain model

**Files:** create the production and test projects, update `DeepSeekSpendWidget.sln`, create `Models/WidgetSnapshot.cs`, `Models/AppSettings.cs`, and model tests.

- [ ] Add `src/DeepSeekSpendWidget/DeepSeekSpendWidget.csproj` targeting `net10.0-windows`, `WinExe`, WPF + Windows Forms, x64, WebView2, Microsoft.Data.Sqlite, and CommunityToolkit.Mvvm. Link the eight existing safe probe sources (`ProbeModels`, host/capture policy, projector, observer, profile helper, snapshot, adapter) under `Adapter/`.
- [ ] Add `tests/DeepSeekSpendWidget.Tests/DeepSeekSpendWidget.Tests.csproj` with xUnit and project reference; add both projects to the solution.
- [ ] Write failing tests proving `WidgetSnapshot.Create` rejects missing/negative values and inconsistent Token arithmetic, and accepts a complete CNY/Asia-Shanghai snapshot.
- [ ] Implement `WidgetSnapshot`, `RefreshState`, and `AppSettings` with decimal amounts, exact Token arithmetic, timestamps, visibility, topmost, autostart, and window coordinates.
- [ ] Run the new model tests and full suite; commit `feat: scaffold production widget domain`.

## Task 2: SQLite cache and settings

**Files:** create `Storage/LocalStore.cs`, `Storage/StoredState.cs`, and `LocalStoreTests.cs`.

- [ ] Write failing tests using a temporary database for schema creation, snapshot/settings round-trip, overwrite semantics, and database recreation after invalid contents.
- [ ] Implement a single-row `snapshot` table and single-row `settings` table. Store only normalized fields, timestamps, and non-sensitive settings; never store raw JSON, endpoint bodies, cookies, headers, or tokens used for authentication.
- [ ] Use transactions so a snapshot is replaced atomically. Initialize defaults with autostart enabled and widget visible; corrupted databases are renamed with a `.corrupt` suffix and recreated.
- [ ] Run store tests, scan the schema/source for forbidden credential fields, run the full suite, and commit `feat: persist widget cache and settings`.

## Task 3: Persistent WebView2 session and production refresh adapter

**Files:** create `LoginWindow.xaml(.cs)`, `Services/DeepSeekSessionService.cs`, `Services/UsageRefreshResult.cs`, and session conversion tests.

- [ ] Write failing tests for converting a complete `DeepSeekUsageSnapshot` into a validated `WidgetSnapshot`, and for returning adapter-incompatible when any required source/value is absent or negative.
- [ ] Implement a dedicated production profile at `%LOCALAPPDATA%\DeepSeekSpendWidget\WebView2`; initialize one WebView2 environment and one login window. Navigate only to `https://platform.deepseek.com/` and the verified `https://platform.deepseek.com/usage` page.
- [ ] For refresh, start the tested network observer, navigate/reload `/usage`, wait up to 10 seconds for wallet, amount, and cost sources, stop observation, aggregate with `DeepSeekUsageSnapshotAdapter`, validate, and return only the normalized snapshot.
- [ ] Keep the session window hidden for background refresh and show it only for tray login/re-login. Disable DevTools. Closing the login window hides it instead of exiting the app.
- [ ] Implement clear-login by disposing the WebView2 window/environment before recursively deleting only the verified dedicated profile directory.
- [ ] Run conversion/full tests and a build; commit `feat: refresh usage through persistent WebView2 session`.

## Task 4: Refresh coordinator, cache fallback, and status state machine

**Files:** create `Services/RefreshCoordinator.cs`, `Services/RetrySchedule.cs`, `ViewModels/WidgetViewModel.cs`, and coordinator/retry tests.

- [ ] Write failing tests for retry delays `1,2,5,10,15,15` minutes, success reset, single-flight coalescing, manual refresh bypassing delay, and retaining the previous snapshot on failure.
- [ ] Implement `RetrySchedule` and a coordinator that exposes `SnapshotChanged`, `StateChanged`, and `LastSuccessfulAt`; only one refresh runs, and additional triggers coalesce into one follow-up refresh.
- [ ] On success, write SQLite first, then atomically publish the complete snapshot and schedule the next refresh one minute after completion. On failure, keep cache and set `Stale`, `LoginRequired`, or `AdapterIncompatible` without partial writes.
- [ ] Implement `WidgetViewModel` with CommunityToolkit properties/commands, CNY and Token formatting, last-update/status text, and a single atomic `ApplySnapshot` method.
- [ ] Run coordinator/full tests; commit `feat: coordinate safe periodic usage refresh`.

## Task 5: Compact widget and floating Token popup

**Files:** create `WidgetWindow.xaml(.cs)` and UI behavior helpers/tests where logic is separable.

- [ ] Build a fixed-size, borderless, transparent, no-taskbar, no-Alt-Tab horizontal widget with four equal data columns: current balance, today cost, month cost, today total Token.
- [ ] Implement the Token area as a toggle whose WPF `Popup` contains three horizontal columns for input/output/total Token. The popup must not resize the widget, closes on outside click/second click, and uses placement fallback near screen edges.
- [ ] Show last successful update and refresh/stale/login/adapter status in compact helper text. Keep old values visible while refreshing and switch all four values in one binding update.
- [ ] Add left-button dragging and save coordinates on drag end. Restore visibility/position from settings and recover into the current monitor work area.
- [ ] Build and run the suite; commit `feat: add compact desktop usage widget`.

## Task 6: Desktop placement, tray, autostart, and single instance

**Files:** create `Services/DesktopWindowPlacementService.cs`, `Services/TrayController.cs`, `Services/AutostartService.cs`, `Services/SingleInstanceGuard.cs`, update `App.xaml(.cs)`, and add focused service tests.

- [ ] Implement a named per-user mutex; a second launch exits without creating another tray icon or window.
- [ ] Implement current-user autostart at `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, default enabled, with quoted executable path and reversible toggle.
- [ ] Implement desktop mode using the Explorer WorkerW/Progman hierarchy and topmost mode using `Topmost=true`; safely fall back to a normal non-topmost window if Explorer handles are unavailable. Reapply placement after Explorer/display changes.
- [ ] Add a tray icon and menu: show/hide, refresh now, always on top, start with Windows, login/re-login, clear local login, exit. Persist toggles immediately; only Exit shuts down.
- [ ] Compose store, session, coordinator, view model, window, tray, and guard in `App`. Load cached snapshot before showing, start background refresh, dispose all resources on exit.
- [ ] Run service/full tests and build; commit `feat: add tray and Windows application lifetime`.

## Task 7: Privacy, packaging, and end-to-end acceptance

**Files:** create `README.md`, optional `scripts/publish.ps1`, and privacy/acceptance tests; no raw response fixtures.

- [ ] Add tests scanning SQLite schema, persisted settings, and log output to ensure forbidden names/values (`authorization`, cookies, access/refresh tokens, password, API key, bearer) are never persisted.
- [ ] Build and test Release, then publish self-contained x64 to `artifacts/publish/win-x64` with single-file disabled for reliable WebView2 native loading.
- [ ] Launch the published executable, confirm one tray icon and one widget, cached values appear, manual refresh succeeds against the existing login profile, and the four headline values plus Token popup arithmetic match the verified probe snapshot.
- [ ] Exercise show/hide, topmost toggle, drag/restart position restoration, autostart toggle, login window, and second-instance rejection on the current Windows machine.
- [ ] Inspect `%LOCALAPPDATA%\DeepSeekSpendWidget` and the repository for credential/raw-response leakage. Run `git diff --check`, full Release tests, and `git status --short`.
- [ ] Commit `docs: document and verify DeepSeek spend widget MVP` and record only non-sensitive acceptance results.

## Completion audit

- [ ] Production executable is the compact widget, not the probe.
- [ ] Tray menu, single instance, autostart, login/re-login, clear session, show/hide, refresh, topmost, drag/restore all work.
- [ ] Cached values survive restart; failures keep old data and never write partial snapshots.
- [ ] Background and manual refresh use only the persistent WebView2 same-origin session and the tested allowed-response adapter.
- [ ] Today/month use Asia/Shanghai and total Token equals input + output.
- [ ] Full tests/build/publish pass and no secrets or raw responses are committed or persisted outside WebView2.
