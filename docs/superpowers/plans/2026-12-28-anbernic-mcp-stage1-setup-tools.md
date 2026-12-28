# Anbernic MCP, Stage 1: Setup Tools Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An MCP server on a Windows PC that lets Claude see an Anbernic handheld, install and fix games, and back up saves, with every write approved first.

**Architecture:** `AnbernicMcp.Core` holds the dashboard HTTP client and all features; `AnbernicMcp` is a thin stdio MCP host. Writes are planned by `plan_` tools, held in memory, and carried out only by `apply_change`. Integration tests run the real MustardOS 2606.0 dashboard server (`muweb`) in Docker against a pretend card.

**Tech Stack:** C# / .NET 10, `ModelContextProtocol` 2.5.0, `Microsoft.Extensions.Hosting` 10.0.16, `xunit.v3` 4.0.4 (Microsoft Testing Platform), `Testcontainers` 4.17.0, Docker Desktop.

**Spec:** `docs/superpowers/specs/2026-12-28-anbernic-mcp-design.md`. Read it with this plan.

## Global Constraints

- Project root: `E:\projects\sandbox\ai\anbernic-mcp`. It is not yet a git repository.
- The PC has .NET 9, 10 and 11 RC SDKs: `global.json` pins 10.
- MCP over stdio: stdout carries only the protocol; all logging goes to stderr.
- HTTP only to `ANBERNIC_URL` (default `http://muos.local`). The one other outbound request is PortMaster's `ports.json` from GitHub, carrying nothing about the user. No SSH.
- `ANBERNIC_BACKUP_DIR` defaults to `%USERPROFILE%\AnbernicBackups`.
- `boot` is never written. `system` is written only under `share/info/config/`, with header `X-muOS-System-Write: confirm`. No `..` and no segment starting with a dot in any write.
- Only `apply_change` writes to the handheld. It carries `_meta["anthropic/requiresUserInteraction"] = true` (a JSON boolean).
- A summary is one line, at most 200 characters. A change expires after 15 minutes and is used once.
- Every file about to be replaced is first copied to `<backup dir>/replaced/<time>/`.
- The server removes nothing from the handheld except its own `MUOS/anbernic-staging` folder.
- The unlock code is sent once and never retried. The session token is never returned or logged.
- Tool and parameter names are exactly those in the spec's table (snake_case in C# signatures too).
- The dashboard sends booleans as `0`/`1`. Card file systems ignore letter case.
- Tests: `dotnet test --project <dir> --filter-class "*Name"`. Docker Desktop must be running for `AnbernicMcp.DashboardTests`; it was installed but stopped when this plan was written.

## Review Focus

1. A file on the card differs only in letter case (`SCPH1001.BIN` vs `scph1001.bin`): it is the same file, so it is skipped, refused or copied aside, never silently overwritten. (Tasks 3, 11)
2. Two discs contain files with the same name (`Track 01.bin`): the plan is refused and names both. (Task 11)
3. A config file has Windows line endings or is not UTF-8: edits match and keep CRLF; non-UTF-8 is refused. (Task 9)
4. Wi-Fi drops during an apply: no game or playlist appears, the message says what happened, and a new plan succeeds. (Task 12)
5. A title or file name the card cannot hold (`: * ? " < > |`, leading dot, newline, very long): refused at plan time, and summaries stay one line. (Tasks 8, 11)

## File Structure

```
global.json  Directory.Build.props  Directory.Packages.props  .gitignore  AnbernicMcp.slnx  README.md
src/AnbernicMcp.Core/
  Settings.cs  AnbernicException.cs  Registration.cs
  Device/     DevicePath.cs  DeviceState.cs  CardLayout.cs
  Dashboard/  DashboardClient.cs  DashboardFiles.cs  Models.cs
  Screen/     ScreenCapture.cs
  Files/      FileReader.cs  SecretMask.cs  TextEdit.cs  TextDiff.cs  EditPlanner.cs
  Changes/    PendingChanges.cs  BackupStore.cs  DeviceWriter.cs
  Games/      FolderNames.cs  CoreCatalogue.cs  BiosInspector.cs  PortCatalogue.cs  GameCheck.cs  DiscSet.cs  InstallPlanner.cs
  Saves/      SaveBackups.cs
src/AnbernicMcp/
  Program.cs  ToolRunner.cs  Tools/{DeviceTools,FileTools,GameTools,SaveTools,ChangeTools}.cs
tests/AnbernicMcp.Tests/            pure logic and the MCP host
tests/AnbernicMcp.DashboardTests/   DashboardFixture.cs + one test file per feature
tests/dashboard/                    Dockerfile  entrypoint.sh  status.sh  screen.sh  seed/
```

---

### Task 1: Solution skeleton and `DevicePath`

**Files:**
- Create: `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.gitignore`, `AnbernicMcp.slnx`, the two `src` projects, `tests/AnbernicMcp.Tests`
- Create: `src/AnbernicMcp.Core/AnbernicException.cs`, `src/AnbernicMcp.Core/Device/DevicePath.cs`
- Test: `tests/AnbernicMcp.Tests/DevicePathTests.cs`

**Interfaces:**
- Produces:
  - `enum ErrorKind { Invalid, Unreachable, NeedsUnlock, Refused, NotFound, Busy, NoSpace, LockedOut, Unavailable }`
  - `sealed class AnbernicException(ErrorKind kind, string message, Exception? inner = null) : Exception` with `ErrorKind Kind`
  - `sealed record DevicePath`: `static DevicePath Of(string root, string relative = "")`, `string Root`, `string Relative`, `string Name`, `DevicePath? Parent`, `DevicePath Combine(string child)`, `bool IsCard` (mmc, sdcard, usb), `void EnsureWritable()`, `string ToUrlPath()`, `ToString()` → `"mmc/ROMS/PS"`

- [ ] **Step 1: Initialise the repository and projects**

`git init`. `global.json`:

```json
{
  "sdk": { "version": "10.0.100", "rollForward": "latestFeature" },
  "test": { "runner": "Microsoft.Testing.Platform" }
}
```

`Directory.Build.props`: `net10.0`, `Nullable` and `ImplicitUsings` enabled, `TreatWarningsAsErrors` true. `Directory.Packages.props`: central package management with the versions in Tech Stack. The test project has `<OutputType>Exe</OutputType>`, references `xunit.v3` and both `src` projects. `.gitignore`: `bin/`, `obj/`, `publish/`.

- [ ] **Step 2: Write the failing tests**

```csharp
[Theory]
[InlineData("mmc", "../x")] [InlineData("mmc", "a/../b")] [InlineData("mmc", "/a")]
[InlineData("mmc", "a\\b")] [InlineData("mmc", "a//b")] [InlineData("mmc", "a\nb")] [InlineData("nas", "a")]
public void Of_rejects(string root, string relative) =>
    Assert.Throws<AnbernicException>(() => DevicePath.Of(root, relative));

[Theory]
[InlineData("boot", "x")] [InlineData("system", "share/language/x.json")] [InlineData("system", "share/info/configx/a")]
[InlineData("mmc", ".hidden")] [InlineData("mmc", "a/.b/c")] [InlineData("mmc", "")]
public void EnsureWritable_rejects(string root, string relative) =>
    Assert.Throws<AnbernicException>(() => DevicePath.Of(root, relative).EnsureWritable());

[Theory]
[InlineData("mmc", "ROMS/PS/a.chd")] [InlineData("system", "share/info/config/retroarch.cfg")]
public void EnsureWritable_allows(string root, string relative) =>
    DevicePath.Of(root, relative).EnsureWritable();

[Fact]
public void ToUrlPath_escapes_each_segment() =>
    Assert.Equal("mmc/ROMS/PS/Game%20%28Disc%201%29%20%232.chd",
        DevicePath.Of("mmc", "ROMS/PS/Game (Disc 1) #2.chd").ToUrlPath());
```

- [ ] **Step 3: Run `dotnet test --project tests/AnbernicMcp.Tests`** — Expected: FAIL, `DevicePath` does not exist.
- [ ] **Step 4: Implement the two types.** `Of` throws `Invalid`, `EnsureWritable` throws `Refused`. Reads may contain dot segments; only `EnsureWritable` refuses them.
- [ ] **Step 5: Run the tests** — Expected: PASS.
- [ ] **Step 6: Commit** — `git add -A && git commit -m "Add solution skeleton and DevicePath"`

---

### Task 2: Dashboard test image, fixture and unlock

**Files:**
- Create: `tests/dashboard/{Dockerfile,entrypoint.sh,status.sh,screen.sh}`, `tests/dashboard/seed/`
- Create: `tests/AnbernicMcp.DashboardTests/` (project, `DashboardFixture.cs`, `UnlockTests.cs`)
- Create: `src/AnbernicMcp.Core/Dashboard/{DashboardClient.cs,Models.cs}`

**Interfaces:**
- Consumes: `DevicePath`, `AnbernicException`
- Produces:
  - `record AuthState(bool Required, bool ReadOnly, bool Unlocked)`, `record StorageRoot(string Id, string Label, bool Protected)`
  - `sealed partial class DashboardClient(Uri baseUrl, HttpMessageHandler? handler = null) : IDisposable`: `Task<AuthState> GetAuthAsync(CancellationToken)`, `Task UnlockAsync(string code, CancellationToken)`, `Task EnsureUnlockedAsync(CancellationToken)`, `Task<IReadOnlyList<StorageRoot>> GetRootsAsync(CancellationToken)`, `Task<string> GetStringAsync(string relativeUrl, CancellationToken)`
  - `DashboardFixture` (xUnit collection `"dashboard"`): `Uri BaseUrl`, `Task<string> CurrentCodeAsync()`, `Task<DashboardClient> UnlockedClientAsync()` (cached), `Task ExecAsync(string shell)` (throws on non-zero exit), `Task WriteFileAsync(string containerPath, byte[] content)`, `Task<byte[]?> ReadFileAsync(string containerPath)`, `Task ResetCardsAsync()`, `Task SetRunningAsync(string process, string? contentName = null)`

- [ ] **Step 1: Build the image**

The Dockerfile (base `debian:bookworm-slim`, packages `gcc libc6-dev git ca-certificates`) clones `https://github.com/MustardOS/frontend` at tag `2606.0_Andromeda` and compiles:

```sh
gcc -O2 -D_GNU_SOURCE -DMINIZ_NO_ZLIB_COMPATIBLE_NAMES -I. -I./vendor -o /muweb \
  module/muweb.c common/base/image_ext.c common/base/totp.c common/content/lookup.c \
  common/content/core/state_preview.c common/storage/mount.c vendor/miniz/miniz.c -lpthread -lm
```

If it fails on a missing macro or library, take the flags from the repository's build include files; do not patch the source.

`entrypoint.sh` creates `/run/web/state`, `/run/fake`, `/mnt/{boot,mmc,usb}`, starts `status.sh`, then runs:

```sh
exec /muweb --root /run/web --port 80 --secret /run/fake/secret \
  --file-root boot=/mnt/boot --file-root mmc=/mnt/mmc --file-root sdcard=/mnt/sdcard \
  --file-root usb=/mnt/usb --file-root system=/opt/muos \
  --storage /mnt/mmc/MUOS --share /opt/muos/share \
  --screen-script /opt/fake/screen.sh --screen-image /run/fake/screen.png --screen-interval 60
```

`status.sh` rewrites `/run/web/state/status.json` every second in this shape, taking `process` from `/run/fake/process` (default `muxfrontend`) and `content` from `/run/fake/content.json` (default `null`); `detail.json` is written once:

```json
{"epoch":0,"device":{"name":"Anbernic RG40XX-H","version":"2606.0","build":"test"},
 "battery":{"capacity":80,"voltage":3900,"charging":0},
 "running":{"process":"muxfrontend","module":null,"elapsed":0,"content":null},"storage":[]}
```

`screen.sh` gets `<image> <all|private>`: writes a 1x1 PNG to `<image>` and `ok 0` to `<image>.state`, or only `hidden 0` when `/run/fake/hidden` exists.

`seed/` holds: `opt/muos/share/info/manifest/core.json` with `Sony PlayStation` (friendly `ps`, `psx`, `ps1`; BIOS `scph101.bin` hash `6E3735FF4C7DC899EE98981385F6F3D0`, `scph7001.bin` hash `1e68c231d0896b7eadcad1d7d8e76129`) and `Sega Mega CD` (friendly `segacd`, `megacd`); `mnt/mmc/MUOS/info/manifest/assign.json` = `{"ps":"Sony PlayStation","psx":"Sony PlayStation","segacd":"Sega Mega CD"}`; `mnt/mmc/ROMS/`. `ResetCardsAsync` empties `/mnt/mmc` and `/mnt/sdcard` and copies the seed back.

- [ ] **Step 2: Write the fixture and failing tests**

The fixture builds with `ImageFromDockerfileBuilder` (context `tests/dashboard`), runs with `WithPortBinding(80, true)`, `WithTmpfsMount("/mnt/sdcard")` (the dashboard lists a removable card only if it is a mount point), waits for HTTP on `/api/auth`, and gets the code with `/muweb --root /run/web --secret /run/fake/secret --show-code`.

```csharp
[Fact] public async Task Locked_until_the_code_is_sent()
{
    using var client = new DashboardClient(fx.BaseUrl);
    var before = await client.GetAuthAsync(ct);
    Assert.True(before.Required); Assert.False(before.Unlocked);
    await Assert.ThrowsAsync<AnbernicException>(() => client.EnsureUnlockedAsync(ct));
    await client.UnlockAsync(await fx.CurrentCodeAsync(), ct);
    Assert.True((await client.GetAuthAsync(ct)).Unlocked);
}

[Theory] [InlineData("12345")] [InlineData("abcdef")]
public async Task A_malformed_code_is_not_sent(string code) { /* ErrorKind.Invalid, and a counting handler saw no request */ }

[Fact] public async Task Lists_both_cards() // ids contain "mmc", "sdcard", "system", "boot"; not "usb"

[Fact] public async Task Unreachable_host_says_so() // new DashboardClient(new Uri("http://127.0.0.1:1")) → ErrorKind.Unreachable
```

Do not add more than one wrong-code test: five lock the client out.

- [ ] **Step 3: Run `dotnet test --project tests/AnbernicMcp.DashboardTests`** — Expected: image builds; tests FAIL, `DashboardClient` does not exist.
- [ ] **Step 4: Implement the client.** `SocketsHttpHandler` by default; `HttpClient.Timeout` infinite, 15 s cancellation on these short calls. `POST api/session` with header `X-muOS-Code` and an empty body; keep `token` and send it as `X-muOS-Session`. Status mapping: 401 → `NeedsUnlock` (on unlock: "that code is wrong or has expired"), 404 → `NotFound`, 409 → `Busy`, 429 → `LockedOut`, 507 → `NoSpace`, 400 "Authentication is turned off" on unlock → success, other → `Refused` with the dashboard's `error` text. Connection failures → `Unreachable` naming `ANBERNIC_URL` and "asleep, Wi-Fi or dashboard off". Add a JSON converter reading `0`/`1` as bool. `EnsureUnlockedAsync` throws `NeedsUnlock` when required and not unlocked.
- [ ] **Step 5: Run the tests** — Expected: PASS.
- [ ] **Step 6: Commit** — `git commit -m "Add dashboard client unlock and Docker test dashboard"`

---

### Task 3: Files through the dashboard

**Files:**
- Create: `src/AnbernicMcp.Core/Dashboard/DashboardFiles.cs`
- Test: `tests/AnbernicMcp.DashboardTests/FilesTests.cs`

**Interfaces:**
- Produces:
  - `record FileEntry(string Name, bool IsDirectory, bool IsLink, long Bytes, DateTimeOffset Modified)`
  - `record Listing(bool Protected, long TotalBytes, long FreeBytes, IReadOnlyList<FileEntry> Items)`
  - on `DashboardClient`: `Task<Listing?> BrowseAsync(DevicePath folder, CancellationToken)` (null when absent), `Task<FileEntry?> FindAsync(DevicePath path, CancellationToken)` (via the parent listing; ignores letter case when `IsCard`), `Task DownloadAsync(DevicePath file, Stream destination, CancellationToken)`, `Task<byte[]> ReadTailAsync(DevicePath file, int maxBytes, CancellationToken)`, `Task<byte[]> ReadStartAsync(DevicePath file, int maxBytes, CancellationToken)`, `Task UploadAsync(DevicePath file, Stream content, long length, IProgress<long>? sent, CancellationToken)`, `Task MoveAsync(DevicePath from, DevicePath to, CancellationToken)`, `Task RemoveStagingAsync(DevicePath folder, CancellationToken)`

- [ ] **Step 1: Write the failing tests** (each starts with `ResetCardsAsync`)

```csharp
[Fact] // upload creates folders, browse and download agree
public async Task Upload_then_read_back()
{
    var path = DevicePath.Of("sdcard", "ROMS/PS/Game (Disc 1) #2.bin");
    var bytes = RandomNumberGenerator.GetBytes(300_000);
    await client.UploadAsync(path, new MemoryStream(bytes), bytes.Length, null, ct);
    Assert.Equal(bytes.Length, (await client.FindAsync(path, ct))!.Bytes);
    var copy = new MemoryStream(); await client.DownloadAsync(path, copy, ct);
    Assert.Equal(bytes, copy.ToArray());
    Assert.Equal(bytes[^1000..], await client.ReadTailAsync(path, 1000, ct));
}

[Fact] public async Task Find_ignores_case_on_a_card()      // upload "scph101.bin", FindAsync "SCPH101.BIN" → not null
[Fact] public async Task Browse_of_a_missing_folder_is_null()
[Fact] public async Task Upload_without_unlock_is_NeedsUnlock()   // fresh client; file not created
[Fact] public async Task Move_replaces_the_target()
[Fact] public async Task RemoveStaging_refuses_any_other_folder()  // "mmc/ROMS" → ErrorKind.Refused, folder still there
[Fact] public async Task System_config_can_be_written_and_boot_cannot()  // system/share/info/config/a.cfg ok; boot/x → Refused
```

- [ ] **Step 2: Run `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*FilesTests"`** — Expected: FAIL.
- [ ] **Step 3: Implement.** Endpoints: `api/files/{root}/browse|download|upload|move|remove/{ToUrlPath()}`; move body is the destination's `Relative` (same root only). Every write calls `EnsureWritable()` first and adds the system header for `system`. `UploadAsync` calls `EnsureUnlockedAsync` before sending (the dashboard rejects early and drops the connection), sets `Content-Length`, and never chunks. Transfers abort after 30 s without progress, not after a total time. `RemoveStagingAsync` accepts only `MUOS/anbernic-staging` and paths below it. Tail and start use `Range: bytes=-N` and `bytes=0-{N-1}`.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add dashboard file operations"`

---

### Task 4: Device status, card layout, menu guard

**Files:**
- Create: `src/AnbernicMcp.Core/Device/{DeviceState.cs,CardLayout.cs}`
- Test: `tests/AnbernicMcp.DashboardTests/DeviceStateTests.cs`

**Interfaces:**
- Produces:
  - `record RunningContent(string Name, string System, string Core)`
  - `record DeviceStatus(long Epoch, string Version, string Build, int? BatteryPercent, bool Charging, string Process, string? Module, RunningContent? Content, JsonElement Storage)`
  - `class DeviceState(DashboardClient, TimeProvider)`: `Task<DeviceStatus> ReadAsync(CancellationToken)`, `Task<JsonElement> ReadDetailAsync(CancellationToken)`, `Task<DeviceStatus> EnsureInMenusAsync(CancellationToken)`
  - `class CardLayout(DashboardClient)`: `Task<IReadOnlyList<string>> GetCardsAsync(CancellationToken)` (`mmc`, `sdcard` as present), `Task<DevicePath> LocateAsync(string location, CancellationToken)` for `bios`, `info/manifest`, `save`, `pickles`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task In_menus_passes()                 // returns Process "muxfrontend", Content null
[Fact] public async Task Running_game_is_refused()         // SetRunningAsync("retroarch", "Crash") → ErrorKind.Refused, message contains "Crash"
[Fact] public async Task Stale_status_is_refused()         // kill status.sh; EnsureInMenusAsync → ErrorKind.Unavailable
[Fact] public async Task Location_prefers_sd2_when_it_has_the_folder()
// no sdcard/MUOS/save → mmc/MUOS/save; after creating sdcard/MUOS/save → sdcard/MUOS/save
```

- [ ] **Step 2: Run with `--filter-class "*DeviceStateTests"`** — Expected: FAIL.
- [ ] **Step 3: Implement.** Read `state/status.json` and `state/detail.json`. `EnsureInMenusAsync` reads once, then polls each second until `epoch` is larger than the first reading (give up after 12 s → `Unavailable`), then requires `running.process == "muxfrontend"` and `running.content == null`. `LocateAsync` returns `sdcard/MUOS/<location>` when that folder exists, else `mmc/MUOS/<location>`.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add device state and card layout"`

---

### Task 5: MCP server with `device_status`, `unlock`, `list_files`

**Files:**
- Create: `src/AnbernicMcp.Core/{Settings.cs,Registration.cs}`, `src/AnbernicMcp/{Program.cs,ToolRunner.cs,Tools/DeviceTools.cs,Tools/FileTools.cs}`
- Test: `tests/AnbernicMcp.Tests/HostTests.cs`

**Interfaces:**
- Consumes: `DashboardClient`, `DeviceState`, `CardLayout`
- Produces:
  - `record Settings(Uri Url, string BackupDir)` with `static Settings FromEnvironment(Func<string, string?> read)`
  - `IServiceCollection AddAnbernic(this IServiceCollection, Settings)` (later tasks add registrations here)
  - `static Task<T> ToolRunner.RunAsync<T>(Func<Task<T>>)`: turns `AnbernicException` into `McpException` with the same message
  - Tools `device_status()`, `unlock(code)`, `list_files(root, path)`

- [ ] **Step 1: Write the failing tests** (start the built server: `StdioClientTransport` with `Command = "dotnet"`, `Arguments = [AnbernicMcp.dll in AppContext.BaseDirectory]`, `ANBERNIC_URL = http://127.0.0.1:1`, then `McpClient.CreateAsync`)

```csharp
[Fact] public async Task Lists_the_first_three_tools()   // names include device_status, unlock, list_files
[Fact] public async Task Unreachable_handheld_is_a_readable_error()
{
    var result = await client.CallToolAsync("device_status", cancellationToken: ct);
    Assert.True(result.IsError);
    Assert.Contains("ANBERNIC_URL", ((TextContentBlock)result.Content[0]).Text);
}
[Fact] public void Settings_have_the_documented_defaults()  // http://muos.local and %USERPROFILE%\AnbernicBackups
```

- [ ] **Step 2: Run `dotnet test --project tests/AnbernicMcp.Tests --filter-class "*HostTests"`** — Expected: FAIL.
- [ ] **Step 3: Implement.** `Program.cs`: `Host.CreateApplicationBuilder`, clear log providers, console logger with `LogToStandardErrorThreshold = LogLevel.Trace`, `AddAnbernic`, `AddMcpServer().WithStdioServerTransport().WithTools<...>()`. Tool classes are `[McpServerToolType]` with constructor injection; each tool has `[McpServerTool(Name = ..., ReadOnly = true)]` and a `[Description]` that says when to use it. `device_status` returns JSON text: status, detail's `runtime`, cards present, where `save`, `pickles` and `bios` live, and a warning line when Authentication is off. `list_files` returns items and free space.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add MCP host with status, unlock and list tools"`

---

### Task 6: `see_screen`

**Files:**
- Create: `src/AnbernicMcp.Core/Screen/ScreenCapture.cs`; Modify: `Tools/DeviceTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.DashboardTests/ScreenTests.cs`

**Interfaces:**
- Produces: `class ScreenCapture(DashboardClient, TimeProvider)`: `Task<byte[]> CaptureAsync(CancellationToken)` (PNG); tool `see_screen()` returning `ImageContentBlock.FromBytes(png, "image/png")`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Returns_a_png()                    // first 8 bytes are the PNG signature
[Fact] public async Task Two_captures_in_a_row_both_succeed()   // second waits out the 10 s gap
[Fact] public async Task Private_screen_is_reported()        // touch /run/fake/hidden → ErrorKind.Unavailable, "leave that screen"
[Fact] public async Task Needs_unlock()                      // fresh client → ErrorKind.NeedsUnlock
```

- [ ] **Step 2: Run with `--filter-class "*ScreenTests"`** — Expected: FAIL.
- [ ] **Step 3: Implement.** `POST api/screen`; poll `GET api/screen` each second for up to 15 s; succeed when `state == "ok"`, `captured > 0` and `age <= seconds since the POST`, then `GET api/screen/image`. On timeout: `hidden` → withheld message, else capture failed. 404 → "turn Remote View on"; 403 → "needs Authentication".
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add see_screen"`

---

### Task 7: `read_file` with secret masking

**Files:**
- Create: `src/AnbernicMcp.Core/Files/{SecretMask.cs,FileReader.cs}`; Modify: `Tools/FileTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.Tests/SecretMaskTests.cs`, `tests/AnbernicMcp.DashboardTests/FileReaderTests.cs`

**Interfaces:**
- Produces:
  - `static class SecretMask`: `string Mask(string text)`, `IReadOnlyList<(string Key, string Value)> Secrets(string text)`, `const string Placeholder = "********"`
  - `record TextFile(string Text, long TotalBytes, bool Truncated)`
  - `class FileReader(DashboardClient)`: `Task<TextFile> ReadAsync(DevicePath file, int? tailLines, CancellationToken)`, `const int MaxBytes = 102400`; tool `read_file(root, path, tail_lines?)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("cheevos_password = \"hunter2\"", "cheevos_password = ********")]
[InlineData("  \"api_token\": \"abc\",", "  \"api_token\": ********")]
[InlineData("ClientSecret=xyz", "ClientSecret=********")]
[InlineData("video_scale = \"2\"", "video_scale = \"2\"")]
public void Masks_secret_values(string input, string expected) => Assert.Equal(expected, SecretMask.Mask(input));

// dashboard
[Fact] public async Task Tail_returns_the_last_lines()        // 500 lines, tail_lines 3 → lines 498..500
[Fact] public async Task Large_file_is_cut_at_100_KB_and_marked_truncated()
[Fact] public async Task A_secret_cut_by_the_window_does_not_leak()
// tail of a file whose "password = hunter2" line straddles the 100 KB boundary: no "hunter2" in Text
[Fact] public async Task Binary_file_is_refused()             // contains a NUL byte → ErrorKind.Invalid
```

- [ ] **Step 2: Run both filters** — Expected: FAIL.
- [ ] **Step 3: Implement.** Mask per line: key containing `password`, `token` or `secret` (any case), then `=` or `:`, then a non-empty value up to an optional trailing comma. When the window starts mid-file, drop the first partial line before masking.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add read_file with secret masking"`

---

### Task 8: Pending changes and `apply_change`

**Files:**
- Create: `src/AnbernicMcp.Core/Changes/PendingChanges.cs`, `src/AnbernicMcp/Tools/ChangeTools.cs`; Modify: `Registration.cs`, `Program.cs`
- Test: `tests/AnbernicMcp.Tests/PendingChangesTests.cs`, `HostTests.cs`

**Interfaces:**
- Produces:
  - `record TransferProgress(long Done, long Total, string Message)`
  - `record ApplyContext(string ChangeId, IProgress<TransferProgress>? Progress)`
  - `record PlannedChange(string Id, string Summary, IReadOnlyList<string> Details, DateTimeOffset ExpiresAt)`
  - `class PendingChanges(TimeProvider time, Func<CancellationToken, Task> ensureUnlocked)`: `PlannedChange Add(string summary, IReadOnlyList<string> details, Func<CancellationToken, Task> verify, Func<ApplyContext, CancellationToken, Task<string>> apply)`, `Task<string> ApplyAsync(string changeId, string summary, IProgress<TransferProgress>? progress, CancellationToken)`, `static string Clamp(string summary)`
  - tool `apply_change(change_id, summary)`

- [ ] **Step 1: Write the failing tests** (use a settable `TimeProvider`)

```csharp
[Fact] public async Task Applies_once()                       // second call → ErrorKind.Refused
[Fact] public async Task Summary_must_match_exactly()         // one extra space → Refused, apply not run
[Fact] public async Task Expires_after_15_minutes()           // +15 min 1 s → Refused
[Fact] public async Task Failed_verify_does_not_use_the_change_up()
[Fact] public async Task Failed_apply_does_use_it_up()
[Fact] public async Task Locked_session_blocks_before_verify()
[Fact] public void Clamp_gives_one_line_of_at_most_200()
{
    var s = PendingChanges.Clamp("Install " + new string('x', 400) + "\nsecond line");
    Assert.True(s.Length <= 200); Assert.DoesNotContain('\n', s);
}
// HostTests
[Fact] public async Task Apply_change_always_asks_the_user()
{
    var tool = (await client.ListToolsAsync(cancellationToken: ct)).Single(t => t.Name == "apply_change");
    Assert.True(tool.ProtocolTool.Meta!["anthropic/requiresUserInteraction"]!.GetValue<bool>());
}
```

- [ ] **Step 2: Run `dotnet test --project tests/AnbernicMcp.Tests`** — Expected: FAIL.
- [ ] **Step 3: Implement.** Ids are 12 hex characters. One apply runs at a time. Order: find, compare summary (ordinal), expiry, unused, `ensureUnlocked`, `verify`, mark used, `apply`. The tool is `[McpServerTool(Name = "apply_change", Destructive = true)]` with `[McpMeta("anthropic/requiresUserInteraction", true)]`, takes `IProgress<ProgressNotificationValue>`, and forwards progress through a synchronous `IProgress<TransferProgress>` adapter (`System.Progress<T>` can reorder reports). Register `ensureUnlocked` as `client.EnsureUnlockedAsync`.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add pending changes and apply_change"`

---

### Task 9: `plan_edit`

**Files:**
- Create: `src/AnbernicMcp.Core/Files/{TextEdit.cs,TextDiff.cs,EditPlanner.cs}`, `src/AnbernicMcp.Core/Changes/{BackupStore.cs,DeviceWriter.cs}`; Modify: `Tools/FileTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.Tests/TextEditTests.cs`, `tests/AnbernicMcp.DashboardTests/EditTests.cs`

**Interfaces:**
- Consumes: `SecretMask`, `PendingChanges`, `DeviceState.EnsureInMenusAsync`
- Produces:
  - `record Replacement(string Find, string Replace)`
  - `static class TextEdit`: `string Apply(string text, IReadOnlyList<Replacement> replacements)`
  - `static class TextDiff`: `IReadOnlyList<string> Unified(string before, string after)`
  - `class BackupStore(string backupDir, DashboardClient, TimeProvider)`: `string BackupDir`, `string NewReplacedFolder()`, `Task KeepAsync(DevicePath file, string folder, CancellationToken)` (to `<folder>/<root>/<relative>`)
  - `class DeviceWriter(DashboardClient, BackupStore)`: `Task ReplaceAsync(DevicePath file, byte[] content, CancellationToken)`
  - `class EditPlanner(...)`: `Task<PlannedChange> PlanAsync(DevicePath file, IReadOnlyList<Replacement> replacements, CancellationToken)`; tool `plan_edit(root, path, replacements)` with replacements `[{find, replace}]`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Keeps_crlf_when_find_uses_lf() =>
    Assert.Equal("a = 1\r\nb = 3\r\n",
        TextEdit.Apply("a = 1\r\nb = 2\r\n", [new("a = 1\nb = 2", "a = 1\nb = 3")]));
[Fact] public void Find_must_match_exactly_once()          // zero and two matches → ErrorKind.Invalid
[Fact] public void Empty_find_only_creates()               // on non-empty text → Invalid; on "" → Replace

// dashboard
[Fact] public async Task Edit_applies_and_keeps_the_old_file()  // new content on card; old bytes under replaced/<time>/mmc/...
[Fact] public async Task Creates_a_missing_override_file()
[Fact] public async Task Refuses_to_change_a_secret()      // replacing the value of cheevos_password → Refused at plan time
[Fact] public async Task Diff_masks_secrets()              // unrelated edit in the same file: details contain no secret value
[Fact] public async Task Non_utf8_file_is_refused()        // bytes FF FE 41 → Invalid, file unchanged
[Fact] public async Task File_changed_after_the_plan_is_not_overwritten()
[Fact] public async Task Not_applied_while_a_game_runs()
```

- [ ] **Step 2: Run both filters** — Expected: FAIL.
- [ ] **Step 3: Implement.** Decode with a strict UTF-8 decoder and keep any BOM; refuse files over 1 MB. Compare with newlines normalised to LF, then restore the file's own ending. Refuse when `SecretMask.Secrets(before)` differs from `Secrets(after)`, or a find contains the placeholder. Summary: `Edit mmc/MUOS/pickles/settings/example.ini: 2 replacements` (`Create ...` for a new file). `verify`: the file's bytes equal those planned on, then `EnsureInMenusAsync`. `apply`: `ReplaceAsync` (keep the old copy if the file exists, then one upload).
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add plan_edit"`

---

### Task 10: Systems, BIOS, PortMaster catalogue and `check_game`

**Files:**
- Create: `src/AnbernicMcp.Core/Games/{FolderNames.cs,CoreCatalogue.cs,BiosInspector.cs,PortCatalogue.cs,GameCheck.cs}`, `Tools/GameTools.cs`; Modify: `Registration.cs`, `Program.cs`
- Test: `tests/AnbernicMcp.Tests/{CoreCatalogueTests,PortCatalogueTests}.cs`, `tests/AnbernicMcp.DashboardTests/GameCheckTests.cs`

**Interfaces:**
- Produces:
  - `static string FolderNames.Normalize(string name)` (lower case; remove space, `-`, `_`, `+`)
  - `record BiosFile(string File, string? Md5)`, `record SystemInfo(string Name, IReadOnlyList<string> Aliases, IReadOnlyList<BiosFile> Bios, string? DefaultCore, bool DefaultNeedsBios)`
  - `class CoreCatalogue`: `static CoreCatalogue Parse(string json)`, `SystemInfo? Find(string nameOrAlias)`, `IReadOnlyCollection<SystemInfo> Systems`
  - `class AssignMap`: `static AssignMap Parse(string json)`, `static AssignMap From(CoreCatalogue)`, `string? SystemFor(string folderName)`
  - `class Catalogues(DashboardClient, CardLayout)`: `Task<CoreCatalogue> CoresAsync(CancellationToken)`, `Task<AssignMap> AssignAsync(CancellationToken)`
  - `enum BiosState { Correct, WrongHash, Missing, PresentNoHash }`, `record BiosResult(string File, BiosState State)`, `class BiosInspector(DashboardClient, CardLayout)`: `Task<IReadOnlyList<BiosResult>> CheckAsync(SystemInfo, CancellationToken)`, `static BiosState Judge(string? expectedMd5, string? actualMd5)`
  - `record CataloguePort(string Name, string Title, IReadOnlyList<string> Items, string? Runtime)`, `record PortList(string Source, DateTimeOffset AsOf, IReadOnlyList<CataloguePort> Ports)`
  - `class PortCatalogue(DashboardClient, HttpMessageHandler? internet = null)`: `static IReadOnlyList<CataloguePort> Parse(string json)`, `Task<PortList> GetAsync(CancellationToken)`
  - tool `check_game(title, system?)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Finds_a_system_by_alias()      // Find("PS 1")!.Name == "Sony PlayStation"
[Fact] public void Hash_compare_ignores_case()    // Judge("6E37…", "6e37…") == Correct; actual null → Missing; expected null → PresentNoHash
[Theory] // the three shapes PortMaster writes
[InlineData("""{"info":{"2048.zip":{"attr":{"title":"2048"},"items":["2048.sh","2048"]}}}""")]
[InlineData("""{"data":{"info":{"2048.zip":{"attr":{"title":"2048"},"items":["2048.sh","2048"]}}}}""")]
[InlineData("""{"ports":{"2048.zip":{"attr":{"title":"2048"},"items":["2048.sh","2048"]}}}""")]
public void Parses_port_lists(string json) => Assert.Equal("2048", PortCatalogue.Parse(json).Single().Title);
[Fact] public async Task Falls_back_to_github_only_without_a_cache()
// no cache on card → exactly one request to
// https://github.com/PortsMaster/PortMaster-New/releases/latest/download/ports.json, User-Agent "anbernic-mcp"
// dashboard
[Fact] public async Task Reports_bios_states_and_matching_ports()
[Fact] public async Task Without_a_system_says_how_to_get_bios_status()
```

- [ ] **Step 2: Run both filters** — Expected: FAIL.
- [ ] **Step 3: Implement.** `core.json` from `api/tools/core/core.json` (keys are system names; `bios[{file,hash}]`, `friendly[]`, `default`, `libretro.{id}.bios_required`). `assign.json` from `LocateAsync("info/manifest")`, falling back to `AssignMap.From`. BIOS files are under `LocateAsync("bios")`; MD5 the downloaded file. Port cache: `mmc/MUOS/PortMaster/config/*.cache.json`, else `*.source.json`, else GitHub; `AsOf` is the file's date. Installed = a script in `items` exists in `ROMS/Ports`. Title match: normalised title contains the normalised query. A BIOS result never blocks anything.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add check_game"`

---

### Task 11: `plan_install`

**Files:**
- Create: `src/AnbernicMcp.Core/Games/{DiscSet.cs,InstallPlanner.cs}`; Modify: `Tools/GameTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.Tests/DiscSetTests.cs`, `tests/AnbernicMcp.DashboardTests/InstallPlanTests.cs`

**Interfaces:**
- Consumes: `Catalogues`, `CardLayout`, `BiosInspector`, `PendingChanges`
- Produces:
  - `static class DiscSet`: `IReadOnlyList<string> TrackFiles(string file)`, `string? Playlist(IReadOnlyList<string> discFileNames)`
  - `enum CopyAction { New, Skip, Replace }`, `enum CopyStage { Data, Index, Playlist }`
  - `record CopyItem(DevicePath Destination, long Bytes, CopyAction Action, CopyStage Stage, string? SourceFile, byte[]? Content, DateTimeOffset SourceModified)`
  - `record InstallRequest(string System, string Title, IReadOnlyList<string> Files, string? Card, string? Folder, bool Overwrite, IReadOnlyList<string> BiosFiles)`
  - `class InstallPlanner(...)`: `Task<PlannedChange> PlanAsync(InstallRequest, CancellationToken)`; tool `plan_install(system, title, files, card?, folder?, overwrite?, bios_files?)`
  - In this task `apply` throws `NotImplementedException`; Task 12 replaces it.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Cue_pulls_in_its_tracks()     // FILE "Game (Track 1).bin" BINARY → that file, next to the cue
[Fact] public void Gdi_pulls_in_its_tracks()     // 1 0 4 2352 "track 01.bin" 0  and unquoted track02.raw 0
[Fact] public void Missing_track_names_it()      // ErrorKind.NotFound, message contains the file name
[Fact] public void One_disc_has_no_playlist()    // null
[Fact] public void Two_discs_list_in_given_order() => Assert.Equal("b.chd\na.chd\n", DiscSet.Playlist(["b.chd", "a.chd"]));

// dashboard
[Fact] public async Task New_game_goes_to_sd2_and_the_existing_mapped_folder()
[Fact] public async Task Card_with_most_files_in_that_system_wins()
[Fact] public async Task No_mapped_folder_lists_the_accepted_names()     // ErrorKind.Invalid, contains "ps"
[Fact] public async Task Same_size_is_skipped_and_different_size_needs_overwrite()
[Fact] public async Task Existing_file_in_other_case_counts_as_existing()
[Fact] public async Task Two_sources_with_one_name_are_refused()          // both full paths in the message
[Theory] [InlineData("Disc: One")] [InlineData(".hidden")] [InlineData("a\nb")]
public async Task Title_the_card_cannot_hold_is_refused(string title)
[Fact] public async Task Bios_file_is_matched_by_hash_then_name()
[Fact] public async Task Summary_reads_like_the_spec()
// "Install Final Fantasy VII: 4 files (1.3 GB) to sdcard/ROMS/PS, replaces nothing"
```

- [ ] **Step 2: Run both filters** — Expected: FAIL.
- [ ] **Step 3: Implement.** Card: the one whose mapped system folder holds the most files, else `sdcard` if present, else `mmc`; `Card` overrides (an absent card → `NotFound`). Folder: the `ROMS/*` directory on that card that `AssignMap` maps to the system (most files wins); `Folder`, if given, must map to it. Destination names are compared ignoring case. Refuse names with `\ / : * ? " < > |`, control characters, a leading dot, or a trailing dot or space; refuse titles over 100 characters. Stage: `.cue`/`.gdi` = Index, `<title>.m3u` = Playlist (only with two or more given files), everything else Data. An existing playlist is compared by content, not size (a changed disc order has the same size). Free space must cover New plus Replace. `verify`: each source file has the same size and time, each destination is as it was. Details list every item and every BIOS result.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add plan_install"`

---

### Task 12: Staged writes and applying an install

**Files:**
- Modify: `Changes/DeviceWriter.cs`, `Games/InstallPlanner.cs`
- Test: `tests/AnbernicMcp.DashboardTests/InstallApplyTests.cs`

**Interfaces:**
- Produces:
  - `record WriteItem(DevicePath Destination, long Bytes, CopyStage Stage, Func<Stream> Open)`
  - on `DeviceWriter`: `Task StagedAsync(string changeId, IReadOnlyList<WriteItem> items, IProgress<TransferProgress>? progress, CancellationToken)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Two_disc_game_arrives_whole()     // both discs + m3u; no anbernic-staging left
[Fact] public async Task Replaced_file_is_copied_to_the_pc()
[Fact] public async Task Drop_during_upload_changes_nothing()
// client built with a handler that throws HttpRequestException on the 2nd PUT:
// system folder still empty, no m3u, error says "nothing was changed";
// a new plan and apply with a normal client then succeeds and leaves no staging folder
[Fact] public async Task Drop_during_move_reports_what_moved()   // playlist never present without both discs
[Fact] public async Task Progress_ends_at_the_total()
```

- [ ] **Step 2: Run with `--filter-class "*InstallApplyTests"`** — Expected: FAIL with `NotImplementedException`.
- [ ] **Step 3: Implement.** Staging folder `<root>/MUOS/anbernic-staging/<changeId>/<index>-<name>`. Order: remove old `anbernic-staging` on every root in use; upload all; copy aside every destination that exists; move in `CopyStage` order; remove staging. A failed upload says nothing was changed; a failed move lists moved and not moved. Success text lists files written and skipped.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Apply installs through staging"`

---

### Task 13: `backup_saves` and `list_backups`

**Files:**
- Create: `src/AnbernicMcp.Core/Saves/SaveBackups.cs`, `Tools/SaveTools.cs`; Modify: `Registration.cs`, `Program.cs`
- Test: `tests/AnbernicMcp.DashboardTests/BackupTests.cs`

**Interfaces:**
- Produces:
  - `record BackupFile(string Root, string Path, long Bytes, DateTimeOffset Modified, string Sha256)` (`Path` like `MUOS/save/file/a.srm`)
  - `record BackupManifest(DateTimeOffset CreatedAt, bool GameWasRunning, IReadOnlyList<BackupFile> Files)`
  - `record BackupInfo(string Name, DateTimeOffset CreatedAt, int Files, long Bytes, bool GameWasRunning)`
  - `class SaveBackups(...)`: `Task<BackupInfo> CreateAsync(IProgress<TransferProgress>?, CancellationToken)`, `IReadOnlyList<BackupInfo> List()`; tools `backup_saves()`, `list_backups()`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Copies_all_three_save_folders_with_hashes()   // save, pickles/sram, pickles/state
[Fact] public async Task Takes_each_location_from_the_card_the_device_uses()  // save on mmc, pickles on sdcard
[Fact] public async Task Interrupted_backup_is_not_listed()            // failing handler → only a .partial folder
[Fact] public async Task Two_backups_in_one_second_get_different_names()
[Fact] public async Task Warns_when_a_game_is_running()
```

- [ ] **Step 2: Run with `--filter-class "*BackupTests"`** — Expected: FAIL.
- [ ] **Step 3: Implement.** Folder `<backup dir>/saves/<yyyy-MM-dd_HHmmss>` (suffix `-2`, `-3` on clash), written as `<name>.partial`, files under `<root>/<Path>`, `manifest.json` last, then rename. Walk with `BrowseAsync`; skip links.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add save backups"`

---

### Task 14: `plan_restore`

**Files:**
- Modify: `Saves/SaveBackups.cs`, `Tools/SaveTools.cs`
- Test: `tests/AnbernicMcp.DashboardTests/RestoreTests.cs`

**Interfaces:**
- Consumes: `DeviceWriter.StagedAsync`, `PendingChanges`, `DeviceState.EnsureInMenusAsync`
- Produces: `Task<PlannedChange> SaveBackups.PlanRestoreAsync(string backup, string? only, CancellationToken)`; tool `plan_restore(backup, only?)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Restores_only_what_differs_and_deletes_nothing()
[Fact] public async Task Only_limits_to_a_prefix()                 // only = "MUOS/pickles/sram"
[Fact] public async Task Saves_moved_to_the_other_card_are_restored_there()  // details say so
[Fact] public async Task Damaged_backup_is_refused()               // a file's SHA-256 no longer matches the manifest
[Theory] [InlineData("..\\x")] [InlineData("a/b")] [InlineData("nope")]
public async Task Unknown_or_unsafe_backup_name_is_refused(string name)
[Fact] public async Task Not_applied_while_a_game_runs()
[Fact] public async Task Nothing_to_restore_makes_no_change()
[Fact] public async Task Summary_reads_like_the_spec()             // "Restore saves from 2026-12-20 14:30: replaces 3 files, adds 1"
```

- [ ] **Step 2: Run with `--filter-class "*RestoreTests"`** — Expected: FAIL.
- [ ] **Step 3: Implement.** Map each manifest path to the current card for its location (`save` or `pickles`). "Differs" = absent, other size, or other SHA-256 after download. All items are `CopyStage.Data`. `verify`: destinations as planned, backup files still match their hashes, then `EnsureInMenusAsync`.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add restore"`

---

### Task 15: README, registration and the handheld check

**Files:**
- Create: `README.md`
- Test: `tests/AnbernicMcp.Tests/HostTests.cs`

- [ ] **Step 1: Add the failing test** — `ListToolsAsync` returns exactly: `device_status, unlock, see_screen, list_files, read_file, check_game, plan_install, plan_edit, backup_saves, list_backups, plan_restore, apply_change`.
- [ ] **Step 2: Run it, fix any name that differs, run all tests** — `dotnet test --project tests/AnbernicMcp.Tests` and `dotnet test --project tests/AnbernicMcp.DashboardTests` — Expected: PASS.
- [ ] **Step 3: Write `README.md`**: what it does, handheld settings (Web Dashboard on, Authentication on, Remote View on), build, register, environment variables, where backups go, running tests (Docker). Build and register:

```powershell
dotnet publish src/AnbernicMcp -c Release -o publish
```

```powershell
claude mcp add --scope user anbernic -- "E:\projects\sandbox\ai\anbernic-mcp\publish\AnbernicMcp.exe"
```

- [ ] **Step 4: Commit** — `git commit -m "Add README"`
- [ ] **Step 5: With Yury, on the handheld.** Run `backup_saves` first. Record each result in `docs/superpowers/notes/stage1-handheld.md`; a failure is a bug to fix before stage 2.
  - `muos.local` resolves from the PC.
  - `device_status` in the menus and in a game: `running.process` is `muxfrontend` in menus.
  - A two-disc install appears as one entry, and the move is quick.
  - `see_screen` is the right way up, and withheld on the code screen.
  - The backup holds the saves of a game just played.
  - `check_game` used the card's PortMaster cache.
  - The desktop app's permission prompt for `apply_change` shows the summary line.
