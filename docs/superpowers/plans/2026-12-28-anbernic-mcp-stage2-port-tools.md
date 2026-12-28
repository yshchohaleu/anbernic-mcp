# Anbernic MCP, Stage 2: Port Tools Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Claude can start, build, check, push and test-run ports for the handheld, engine-based and native.

**Architecture:** Builds on stage 1 (`DashboardClient`, `DevicePath`, `PendingChanges`, `DeviceWriter`, `PortCatalogue`, `FileReader`, `ScreenCapture`, the Docker test dashboard). Port projects live on the PC in PortMaster's layout; native code is compiled in an emulated arm64 Ubuntu 22.04 container; test runs press buttons through the dashboard inside a window the user approves.

**Tech Stack:** As stage 1, plus the Docker CLI with `linux/arm64` emulation.

**Spec:** `docs/superpowers/specs/2026-12-28-anbernic-mcp-design.md`, stage 2. Stage 1 plan: `2026-12-28-anbernic-mcp-stage1-setup-tools.md`.

**Start only when stage 1 is finished and its handheld check has passed.**

## Global Constraints

- Everything in the stage 1 plan's Global Constraints still applies.
- `ANBERNIC_PORTS_DIR` defaults to `%USERPROFILE%\AnbernicPorts`.
- A port project is `<ports dir>\<name>\package\` (PortMaster's layout) and `\source\` (native only).
- Port names match `^[a-z0-9][a-z0-9._]*$`.
- Builds: `linux/arm64`, Ubuntu 22.04, `--network none` while building, 64-bit only.
- Buttons: `up down left right a b x y l1 r1 l2 r2 l3 r3 select start menu`. Never `lock`, volume or brightness.
- A button window lasts 1 to 15 minutes, default 10, and opens only through `apply_change`.
- Button control needs Remote Controls on, Remote View set to Live, and Remote View not public.
- The server never downloads ports, games or runtimes, and never submits a port.

## Review Focus

1. A script or `build.sh` has Windows line endings: check reports it, push and build refuse with that reason. (Tasks 3, 4, 5)
2. A press is cancelled or the connection drops between press and release: release is still attempted, and the next call behaves normally. (Task 6)
3. The port has written `conf/`, saves or `log.txt` on the handheld: a push never overwrites or deletes them. (Task 5)
4. The ports directory contains spaces or non-ASCII characters: builds still mount it. (Task 3)
5. The package has two `.sh` files, or its script points at another folder: push refuses instead of guessing. (Tasks 4, 5)

## File Structure

```
src/AnbernicMcp.Core/Ports/     PortProjects.cs  PortImporter.cs  PortBuilder.cs  ReadElf.cs  ProcessRunner.cs
                                ScriptRules.cs  SubmissionRules.cs  PortChecker.cs  PortPusher.cs  PortMonitor.cs
src/AnbernicMcp.Core/Remote/    MultipartFrame.cs  ButtonControl.cs
src/AnbernicMcp.Core/Dashboard/ DashboardRemote.cs
src/AnbernicMcp/Tools/          PortTools.cs  ButtonTools.cs
tests/dashboard/                fake-muinput.c  mark-local-input.c  muscreen.sh  (added)
```

---

### Task 1: Trial on the handheld (with Yury)

**Files:**
- Create: `docs/superpowers/notes/port-trial.md`, `trial/trial.c`, `trial/AnbernicTrial.sh`

No server code. It settles what the source cannot, using the dashboard's own web page.

- [ ] **Step 1: Make the trial port.** `trial.c` prints a numbered line each second, forever, unbuffered. `AnbernicTrial.sh` follows the launch script on the PortMaster packaging page with `GAMEDIR=/$directory/ports/anbernictrial/`, `log.txt` capture and `$GPTOKEYB "trial.aarch64" &`. Save it with LF endings. Build:

```powershell
docker run --rm --platform linux/arm64 -v "${PWD}/trial:/t" ubuntu:22.04 sh -c "apt-get update && apt-get install -y gcc libc6-dev && gcc -O2 -o /t/trial.aarch64 /t/trial.c"
```

- [ ] **Step 2: Set up the handheld.** Remote Controls on, Remote View Live, Authentication on. Upload the script to `ROMS/Ports/` and the binary to `ports/anbernictrial/` with the dashboard's Files page.
- [ ] **Step 3: Run the checks** and write each result into `port-trial.md`:
  - Buttons on the Remote View page move through the menus and launch the port.
  - `log.txt` grows (the script and the 22.04 binary run from this card).
  - select+start pressed remotely quits it.
  - Holding a physical button makes the page's presses fail.
  - `/state/status.json` while it runs: copy the `running` object.
  - The card's file system, and the file names in `MUOS/PortMaster/libs/`.
- [ ] **Step 4: Decide.** All pass → continue. Remote presses don't reach menus or ports → stop and ask Yury before Tasks 6 and 7 (the spec's other routes are pressing launch by hand, or SSH). Anything else failing → update the spec, then this plan.
- [ ] **Step 5: Commit** — `git add docs trial && git commit -m "Record port trial results"`

---

### Task 2: Port projects and `new_port`

**Files:**
- Create: `Ports/{PortProjects.cs,PortImporter.cs}`, `Tools/PortTools.cs`; Modify: `Settings.cs`, `Registration.cs`, `Program.cs`
- Test: `tests/AnbernicMcp.Tests/PortProjectTests.cs`, `tests/AnbernicMcp.DashboardTests/NewPortTests.cs`

**Interfaces:**
- Produces:
  - `Settings.PortsDir`
  - `record PortProject(string Name, string Root)` with `PackageDir`, `SourceDir`, `FolderDir` (`package\<name>`), `IReadOnlyList<string> Scripts` (`package\*.sh`)
  - `class PortProjects(string portsDir)`: `PortProject Open(string name)` (`NotFound` if absent), `PortProject Create(string name)` (`Refused` if present)
  - `static class PortScript`: `string? FolderOf(string scriptText)` (first `ports/<folder>` in the script)
  - `class PortImporter(DashboardClient, CardLayout, PortProjects)`: `Task<string> ImportAsync(string name, string from, CancellationToken)`; tool `new_port(name, from)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory] [InlineData("MyGame")] [InlineData(".x")] [InlineData("a b")] [InlineData("..\\x")]
public void Bad_names_are_refused(string name)
[Fact] public void Finds_the_folder_in_a_script() =>
    Assert.Equal("2048", PortScript.FolderOf("GAMEDIR=/$directory/ports/2048/\n"));
[Fact] public async Task Copies_a_port_from_the_card_under_the_new_name()
// package\mygame.sh and package\mygame\...; conf/ and log.txt absent
[Fact] public async Task Copies_a_port_from_a_pc_folder()
[Fact] public async Task Existing_project_is_not_touched()
[Fact] public async Task Unknown_source_lists_the_ports_on_the_card()
```

- [ ] **Step 2: Run both filters** — Expected: FAIL.
- [ ] **Step 3: Implement.** `from` is an existing directory (one `.sh` plus the folder it names, or a whole project), otherwise a port on a card, matched against script names in `ROMS/Ports` without `.sh`, then folder names, ignoring case. The script becomes `<name>.sh`; its text is not edited. Write the source port's folder name to `<project>\origin.txt`. The result says to run `check_port` for names left over.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add port projects and new_port"`

---

### Task 3: `build_port`

**Files:**
- Create: `Ports/{ProcessRunner.cs,ReadElf.cs,PortBuilder.cs}`, `Ports/Dockerfile.default` (embedded resource); Modify: `Tools/PortTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.Tests/BuildTests.cs`, `tests/AnbernicMcp.DashboardTests/BuildTests.cs`

**Interfaces:**
- Produces:
  - `record ProcessResult(int ExitCode, string Output)`, `interface IProcessRunner { Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> args, Action<string>? line, CancellationToken ct); }`
  - `record BinaryInfo(string File, string Machine, Version? MaxGlibc, IReadOnlyList<string> Needed)`
  - `static class ReadElf`: `BinaryInfo Parse(string file, string readelfOutput)`
  - `record BuildResult(bool Succeeded, string OutputTail, IReadOnlyList<BinaryInfo> Binaries, IReadOnlyList<string> MissingLibraries)`
  - `class PortBuilder(IProcessRunner)`: `static IReadOnlyList<string> ImageArgs(PortProject, string dockerfile)`, `static IReadOnlyList<string> RunArgs(PortProject)`, `Task<BuildResult> BuildAsync(PortProject, IProgress<TransferProgress>?, CancellationToken)`, `Task<IReadOnlyList<BinaryInfo>> InspectAsync(PortProject, CancellationToken)`; tool `build_port(name)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Run_args_cut_the_network_and_keep_spaces_whole()
{
    var p = new PortProject("mygame", @"C:\Users\Jo Ané\AnbernicPorts\mygame");
    Assert.Equal(new[] { "run", "--rm", "--platform", "linux/arm64", "--network", "none",
        "-e", "OUT=/port/package/mygame", "-v", p.Root + ":/port", "-w", "/port/source",
        "anbernic-port-mygame", "bash", "build.sh" }, PortBuilder.RunArgs(p));
}
[Fact] public void Reads_machine_libraries_and_newest_glibc()
{
    var info = ReadElf.Parse("x", """
          Machine:                           AArch64
         0x0000000000000001 (NEEDED)             Shared library: [libc.so.6]
          0x0010:   Name: GLIBC_2.34  Flags: none  Version: 3
          0x0020:   Name: GLIBC_2.17  Flags: none  Version: 2
        """);
    Assert.Equal("AArch64", info.Machine); Assert.Equal(new Version(2, 34), info.MaxGlibc);
    Assert.Equal(["libc.so.6"], info.Needed);
}
[Fact] public async Task Docker_not_running_is_reported()   // fake runner → ErrorKind.Unavailable, "start Docker Desktop"
[Fact] public async Task Crlf_build_script_is_refused()     // ErrorKind.Invalid, runner never called
// Docker-backed
[Fact] public async Task Builds_a_C_program_for_arm64()     // binary in package\<name>, Machine AArch64, MaxGlibc <= 2.35
[Fact] public async Task Compile_error_returns_the_tail()
```

- [ ] **Step 2: Run both filters** — Expected: FAIL.
- [ ] **Step 3: Implement.** Dockerfile is `source\Dockerfile` when present, else the default:

```dockerfile
FROM ubuntu:22.04
RUN apt-get update && apt-get install -y --no-install-recommends build-essential cmake pkg-config binutils libsdl2-dev
```

Image: `docker build --platform linux/arm64 -t anbernic-port-<name> -f <dockerfile> <source dir>`. Arguments go through `ProcessStartInfo.ArgumentList`. Inspect every ELF file under `package\<name>` with `readelf -h -d -V` inside the image. Missing = `Needed` minus `libs.aarch64\` minus `libc, libm, libdl, libpthread, librt, libstdc++, libgcc_s, ld-linux-aarch64, libSDL2-2.0` (with their sonames). Report progress per output line.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add build_port"`

---

### Task 4: `check_port`

**Files:**
- Create: `Ports/{ScriptRules.cs,SubmissionRules.cs,PortChecker.cs}`; Modify: `Tools/PortTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.Tests/{ScriptRulesTests,SubmissionRulesTests}.cs`

**Interfaces:**
- Consumes: `PortProject`, `PortScript.FolderOf`, `PortBuilder.InspectAsync`, `PortCatalogue.GetAsync`
- Produces:
  - `enum FindingLevel { Error, Warning, Info }`, `record Finding(FindingLevel Level, string Message)`
  - `static class ScriptRules`: `IReadOnlyList<Finding> Check(byte[] script, PortProject project)`
  - `static class SubmissionRules`: `IReadOnlyList<Finding> Check(PortProject project, IReadOnlyList<CataloguePort> catalogue)`
  - `class PortChecker(...)`: `Task<IReadOnlyList<Finding>> CheckAsync(PortProject, bool forSubmission, CancellationToken)`; tool `check_port(name, for_submission?)`

- [ ] **Step 1: Write the failing tests**, one per rule, each from a valid sample project with one thing broken:

```csharp
// Error: Crlf, NotBash, GamedirElsewhere, NoLogTxt, TwoScripts, SymbolicLink (skip if the OS refuses to create one),
//        NotArm64, NeedsNewerGlibcThanMinGlibc
// Warning: GptkFileMissing, UnknownGptkKey, MissingLibrary, RuntimeNotOnHandheld, DockerUnavailableSoBinaryNotChecked,
//          MissingMinGlibc (empty, but the program needs more than 2.31),
//          OldNameLeft (the name in origin.txt still appears in the script, .gptk, port.json, gameinfo.xml or README.md)
[Fact] public void A_good_project_has_no_errors()
// SubmissionRules errors: missing port.json / README.md / screenshot / gameinfo.xml / licenses,
// screenshot not 640x480 (png and jpg), bad name, port.json "name" != "<name>.zip", items without script or folder,
// missing attr.title|desc|porter|genres, native without "aarch64" in arch, name or script already in the catalogue
[Fact] public void Submission_ends_with_the_testing_reminder()   // Info mentioning testing on several firmwares
```

- [ ] **Step 2: Run both filters** — Expected: FAIL.
- [ ] **Step 3: Implement.** Valid gptk keys: `a b x y l1 l2 l3 r1 r2 r3 start back guide up down left right` and `left_analog_*`, `right_analog_*`; other keys warn. `attr.runtime` (string or list, `.squashfs` added if absent) is looked up in `mmc/MUOS/PortMaster/libs/`, adjusted to what Task 1 recorded. Image size is read from the PNG or JPEG header without a graphics library.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add check_port"`

---

### Task 5: `plan_push_port`

**Files:**
- Create: `Ports/PortPusher.cs`; Modify: `Changes/DeviceWriter.cs`, `Tools/PortTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.DashboardTests/PushTests.cs`

**Interfaces:**
- Consumes: `DeviceWriter.StagedAsync`, `PendingChanges`, `DeviceState.EnsureInMenusAsync`
- Produces:
  - `DeviceWriter.StagedAsync(..., Func<DevicePath, bool>? keepCopy = null)` (default: copy every replaced file)
  - `record PushedFile(string Sha256, long Bytes, DateTimeOffset DeviceModified)`, saved per relative path in `<project>\push-state.json` with the card
  - `class PortPusher(...)`: `Task<PlannedChange> PlanAsync(PortProject, string? card, CancellationToken)`; tool `plan_push_port(name, card?)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task First_push_places_script_and_folder_and_leaves_metadata_on_the_pc()
[Fact] public async Task Second_push_sends_only_what_changed()
[Fact] public async Task A_file_resized_on_the_handheld_is_sent_again()
[Fact] public async Task Conf_is_sent_only_when_missing_and_log_txt_never()
[Fact] public async Task Dot_files_are_left_out_and_listed()
[Fact] public async Task Crlf_script_two_scripts_or_wrong_gamedir_are_refused()
[Fact] public async Task A_file_the_server_did_not_put_there_is_copied_to_the_pc_first()
[Fact] public async Task A_file_the_server_put_there_is_not_copied()
[Fact] public async Task Not_applied_while_a_game_runs()
[Fact] public async Task Summary_reads_like_the_spec()   // "Push port mygame to mmc: 3 changed files (2.1 MB)"
```

- [ ] **Step 2: Run with `--filter-class "*PushTests"`** — Expected: FAIL.
- [ ] **Step 3: Implement.** Card: `card` if given, else where `ports/<name>` exists, else `sdcard` when present, else `mmc`. Script → `ROMS/Ports/<file>`, `package\<name>\**` → `ports/<name>/**`. Send a file when it is absent, its hash differs from push state, or the device size or date differs from push state. Stage: script last (`CopyStage.Playlist`). "The server put it there" = device size and date equal push state. Save push state after a successful apply, reading back device dates.
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add plan_push_port"`

---

### Task 6: Button window and `press_buttons`

**Files:**
- Create: `Dashboard/DashboardRemote.cs`, `Remote/{MultipartFrame.cs,ButtonControl.cs}`, `Tools/ButtonTools.cs`, `tests/dashboard/{fake-muinput.c,mark-local-input.c,muscreen.sh}`; Modify: `tests/dashboard/{Dockerfile,entrypoint.sh}`, `DashboardFixture.cs`, `Registration.cs`, `Program.cs`
- Test: `tests/AnbernicMcp.Tests/MultipartFrameTests.cs`, `tests/AnbernicMcp.DashboardTests/ButtonTests.cs`

**Interfaces:**
- Produces:
  - on `DashboardClient`: `record InputState(IReadOnlyList<string> Buttons, bool Ready, bool LocalActive, bool Locked)`; `Task<InputState?> GetInputAsync(CancellationToken)` (null when Remote Controls is off); `Task SendButtonAsync(string button, bool pressed, CancellationToken)`; `Task<bool> IsRemoteViewPublicAsync(CancellationToken)`; `Task<Stream> OpenLiveAsync(CancellationToken)`
  - `record LiveFrame(bool Hidden, byte[]? Jpeg)`, `static Task<LiveFrame> MultipartFrame.ReadFirstAsync(Stream, CancellationToken)`
  - `class ButtonControl(DashboardClient, PendingChanges, TimeProvider)`: `Task<PlannedChange> PlanAsync(int minutes, CancellationToken)`, `Task<LiveFrame> PressAsync(IReadOnlyList<string> steps, CancellationToken)`, `Task<LiveFrame> FrameAsync(CancellationToken)`; tools `plan_button_control(minutes?)`, `press_buttons(steps)`

- [ ] **Step 1: Extend the test dashboard.** `muweb` gets `--screen-live /opt/fake/muscreen.sh --remote-input --local-priority`; environment switches `REMOTE=0`, `LIVE=0`, `PUBLIC=1` drop or add the matching flags. `muscreen.sh` prints `--muframe\r\nContent-Type: image/jpeg\r\nContent-Length: N\r\n\r\n<bytes>\r\n` (or `text/plain` with `hidden` when `/run/fake/hidden` exists). `fake-muinput` binds the datagram socket `/run/muinput/remote.sock` and appends each message to `/run/muinput/received.log`; `/run/muinput/remote.keys` lists the button names. `mark-local-input` writes the current `CLOCK_MONOTONIC` milliseconds to `/run/muinput/local_activity`.
- [ ] **Step 2: Write the failing tests**

```csharp
[Fact] public async Task No_window_no_press()                 // received.log empty
[Fact] public async Task One_button_presses_and_releases()    // "a 1", "a 0"
[Fact] public async Task A_combo_presses_both_then_releases()  // "select 1","start 1","select 0","start 0"
[Fact] public async Task Window_ends_on_time()
[Fact] public async Task Hidden_screen_is_never_pressed()
[Fact] public async Task Local_use_closes_the_window()        // mark-local-input → Refused; next call "no window"
[Fact] public async Task Lost_session_closes_the_window()     // restart muweb → NeedsUnlock, window closed
[Fact] public async Task Cancelled_press_still_releases()
[Theory] [InlineData("lock")] [InlineData("volume")] [InlineData("a;b")]
public async Task Unknown_button_sends_nothing(string step)
[Fact] public async Task More_than_five_steps_are_refused()
[Theory] [InlineData("REMOTE=0","Remote Controls")] [InlineData("LIVE=0","Live")] [InlineData("PUBLIC=1","public")]
public async Task Plan_names_the_setting_to_change(string env, string word)
[Theory] [InlineData(0)] [InlineData(16)] public async Task Minutes_outside_1_to_15_are_refused(int minutes)
```

`Window_ends_on_time` uses a settable `TimeProvider`.

- [ ] **Step 3: Run both filters** — Expected: FAIL.
- [ ] **Step 4: Implement.** Public = `GET api/screen?peek=1` without a session answers 200. Planning needs no unlock: check Remote Controls and public view then, and Live (the `live` field of `GET api/screen`, which needs a session) then if unlocked and always again in `verify`. Summary `Let Claude press buttons on the handheld for 10 minutes`. For each step: window open; read a live frame and refuse if hidden; press all, wait 80 ms, release all in `finally`; wait 400 ms. After the last step wait 1 s and return a frame. 409 closes the window. Validate every step before sending anything.
- [ ] **Step 5: Run the tests** — Expected: PASS.
- [ ] **Step 6: Commit** — `git commit -m "Add button control"`

---

### Task 7: `port_status`

**Files:**
- Create: `Ports/PortMonitor.cs`; Modify: `Tools/PortTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.DashboardTests/PortStatusTests.cs`

**Interfaces:**
- Consumes: `DeviceState`, `FileReader.ReadAsync`, `ScreenCapture.CaptureAsync`, `ButtonControl.FrameAsync`
- Produces: `record PortStatus(bool Running, IReadOnlyList<JsonElement> Samples, string Log, byte[]? Image, string ImageType, string? Note)`, `class PortMonitor(...)`: `Task<PortStatus> ReadAsync(string name, CancellationToken)`; tool `port_status(name)` returning a text block and an image block

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Reports_running_when_the_status_names_the_port()
[Fact] public async Task Reports_not_running_in_the_menus()
[Fact] public async Task Returns_the_last_100_log_lines_masked()
[Fact] public async Task Missing_log_is_said_not_thrown()
[Fact] public async Task Two_performance_samples_five_seconds_apart()
[Fact] public async Task Hidden_screen_gives_a_note_instead_of_an_image()
```

- [ ] **Step 2: Run with `--filter-class "*PortStatusTests"`** — Expected: FAIL.
- [ ] **Step 3: Implement.** "Running" follows the `running` object recorded in Task 1. Log: `ports/<name>/log.txt` on the card that holds the port. Image: a live frame (`image/jpeg`) when Live, else `ScreenCapture` (`image/png`).
- [ ] **Step 4: Run the tests** — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Add port_status"`

---

### Task 8: README and the end-to-end run

**Files:**
- Modify: `README.md`, `tests/AnbernicMcp.Tests/HostTests.cs`

- [ ] **Step 1: Extend the tool-list test** with `new_port, build_port, check_port, plan_push_port, plan_button_control, press_buttons, port_status`; run every test project — Expected: PASS.
- [ ] **Step 2: Add the port section to `README.md`**: project layout, handheld settings, Docker, what a button window allows ("anything the menus allow").
- [ ] **Step 3: Commit** — `git commit -m "Document port tools"`
- [ ] **Step 4: With Yury, on the handheld.** One engine-based port and one native port, each: `new_port`, `check_port`, build if native, push, button window, launch, `port_status`, quit with select+start. Record in `docs/superpowers/notes/stage2-handheld.md`.
