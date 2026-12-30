# Anbernic MCP, Stage 2: Port Tools Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Claude can start, build, check, push and test-run ports for the handheld, engine-based and native.

**Architecture:** Port projects live on the PC in PortMaster's layout; native code is compiled in an emulated arm64 Ubuntu 22.04 container. The card is read through `ICardReaders` and written through `IChangeRouter`, so `new_port`, `check_port` and pushing work over the USB cable or Wi-Fi like the stage 1 tools. Test runs press buttons through the dashboard, over Wi-Fi, inside a window the user approves.

**Tech Stack:** As stage 1 (.NET 10, `ModelContextProtocol`, xUnit v3, the Docker test dashboard), plus the Docker CLI with `linux/arm64` emulation.

**Spec:** `docs/superpowers/specs/2026-12-28-anbernic-mcp-design.md`, stage 2, with its USB and Linux designs (`2026-12-29-anbernic-mcp-usb-design.md`, `2026-12-29-anbernic-mcp-linux-design.md`). Trial results: `docs/superpowers/notes/port-trial.md`.

**Before starting:**

- Work from a branch that holds the trial (`stage2-port-trial`, commit `e5ca950`) and this plan.
- Task 5 waits for the fix of cut-off reads over the cable (not merged on 2026-12-30). Without it, the PC copy of a file the handheld has rewritten can be cut short before the file is replaced.

## Global Constraints

- Everything in the stage 1 plan's Global Constraints still applies, as the removal, USB and Linux designs changed them.
- USB first: with the handheld on the cable, the cards are read and written over it. A Wi-Fi check never blocks that.
- Button control, the screen and what is running need Wi-Fi. A button window needs the code even with the cable in.
- The server runs on Windows and Linux, and the full tests pass on both.
- `ANBERNIC_PORTS_DIR` defaults to `%USERPROFILE%\AnbernicPorts` (`~/AnbernicPorts` on Linux).
- A port project is `<ports dir>\<name>\package\` (PortMaster's layout) and `\source\` (native only).
- Port names match `^[a-z0-9][a-z0-9._]*$`.
- Builds: `linux/arm64`, Ubuntu 22.04, `--network none` while building, 64-bit only.
- Buttons: `up down left right a b x y l1 r1 l2 r2 l3 r3 select start menu`. Never `lock`, volume or brightness.
- A button window lasts 1 to 15 minutes, default 10, and opens only through `apply_change`.
- Button control needs Remote Controls on, Device Input Priority on, Remote View set to Live, and Remote View not public.
- The server never downloads ports, games or runtimes, and never submits a port.
- Each task that adds a tool adds it, in the same commit, to `HostTests.Offers_exactly_the_tools_in_the_design`, registers its class in `Program.cs`, and adds the phrase its description must hold to `HostTests.Tools_say_when_the_cable_is_enough`.
- Tests: `dotnet test --project <dir> --filter-class "*Name"`, with Docker running.

## Review Focus

1. A button is pressed on the handheld between two of Claude's presses, more than 1.8 s before the next: the window closes and nothing more is pressed. (Task 6)
2. A script or `build.sh` has Windows line endings: check reports it, push and build refuse with that reason. (Tasks 3, 4, 5)
3. The cable is in and Wi-Fi is off: `new_port`, `check_port` and a push work without a code, and button control says it needs Wi-Fi. (Tasks 2, 4, 5, 6)
4. The handheld has written `conf/`, saves or `log.txt`, or rewritten a file the server pushed: a push never touches `conf/` or `log.txt`, and keeps a copy of what it replaces whenever it cannot tell the file is its own. (Task 5)
5. The package has two `.sh` files, its script points at another folder, or starts a program that is not there: check says so, and push refuses the first two. (Tasks 4, 5)

## File Structure

```
src/AnbernicMcp.Core/Ports/     PortProjects.cs  PortImporter.cs  PortBuilder.cs  ReadElf.cs  ProcessRunner.cs
                                ScriptRules.cs  SubmissionRules.cs  PortChecker.cs  PortPusher.cs  PortMonitor.cs
src/AnbernicMcp.Core/Remote/    MultipartFrame.cs  ButtonControl.cs
src/AnbernicMcp.Core/Dashboard/ DashboardRemote.cs
src/AnbernicMcp.Core/Device/    CardNames.cs        (moved out of InstallPlanner)
src/AnbernicMcp.Core/Changes/   CardRoom.cs         (moved out of InstallPlanner)
src/AnbernicMcp/Tools/          PortTools.cs  ButtonTools.cs
tests/dashboard/                fake-muinput.c  mark-local-input.c  muscreen.sh  (added)
```

---

### Task 1: Trial on the handheld (with Yury): done 2026-12-30

- [x] Trial port built, run and recorded in `docs/superpowers/notes/port-trial.md`; code in `trial/`.

Presses from the Remote View page reach a running port, so Tasks 6 and 7 go ahead. What later tasks take from it:

- While a port runs: `{"process":"trial.aarch64","module":"","elapsed":null,"content":{"name":"AnbernicTrial","system":"External - Ports","core":"external"}}`. `name` is the script's name without `.sh`.
- SD1 is exFAT. Runtimes are `.squashfs` files in `mmc/MUOS/PortMaster/libs/`.
- A program built on 22.04 needs glibc 2.34 and runs.
- A launch script whose program is missing ends without a word.
- The play record says `error` for every 64-bit port.

Still open, and checked in Task 6 before anything is built on them.

---

### Task 2: Port projects and `new_port`

**Files:**
- Create: `Ports/{PortProjects.cs,PortImporter.cs}`, `Tools/PortTools.cs`; Modify: `Settings.cs`, `Registration.cs`, `Program.cs`
- Test: `tests/AnbernicMcp.Tests/PortProjectTests.cs`, `HostTests.cs`, `tests/AnbernicMcp.DashboardTests/NewPortTests.cs`

**Interfaces:**
- Consumes: `ICardReaders.OpenAsync`, `ICardReader.BrowseAsync` and `DownloadAsync`, `CardLayout.GetCardsAsync(ICardReader, CancellationToken)`
- Produces:
  - `Settings.PortsDir`
  - `record PortProject(string Name, string Root)` with `PackageDir`, `SourceDir`, `FolderDir` (`package\<name>`), `IReadOnlyList<string> Scripts` (`package\*.sh`)
  - `class PortProjects(string portsDir)`: `PortProject Open(string name)` (`NotFound` if absent), `PortProject Create(string name)` (`Refused` if present)
  - `static class PortScript`: `string? FolderOf(string scriptText)` (first `ports/<folder>` in the script)
  - `class PortImporter(ICardReaders, CardLayout, PortProjects)`: `Task<string> ImportAsync(string name, string from, IProgress<TransferProgress>?, CancellationToken)`; tool `new_port(name, from)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory] [InlineData("MyGame")] [InlineData(".x")] [InlineData("a b")] [InlineData("..\\x")]
public void Bad_names_are_refused(string name)
[Fact] public void Finds_the_folder_in_a_script() =>
    Assert.Equal("2048", PortScript.FolderOf("GAMEDIR=/$directory/ports/2048/\n"));
[Fact] public async Task Copies_a_port_from_the_card_under_the_new_name()
// package\mygame.sh and package\mygame\...; conf/ and log.txt absent
[Fact] public async Task Copies_a_port_over_the_cable_without_wifi()   // ThroughCable, client never unlocked, Wi-Fi dropped
[Fact] public async Task A_copy_that_stops_leaves_no_project()         // DroppingHandler on the second file
[Fact] public async Task Copies_a_port_from_a_pc_folder()
[Fact] public async Task Existing_project_is_not_touched()
[Fact] public async Task Unknown_source_lists_the_ports_on_the_card()
```

`HostTests`: `Settings_have_the_documented_defaults` also asserts `PortsDir` ends in `AnbernicPorts`; the phrase for `new_port` is `it needs no Wi-Fi`.

- [ ] **Step 2: Run both filters.** Expected: FAIL.
- [ ] **Step 3: Implement.** `from` is an existing directory (one `.sh` plus the folder it names, or a whole project), otherwise a port on a card, matched against script names in `ROMS/Ports` without `.sh`, then folder names, ignoring case. The script becomes `<name>.sh`; its text is not edited. Write the source port's folder name to `<project>\origin.txt`. Copy into `<ports dir>\.<name>.partial` and rename when complete. Links are left out and listed. Report progress. The result says to run `check_port` for names left over.
- [ ] **Step 4: Run the tests.** Expected: PASS.
- [ ] **Step 5: Commit.** `git commit -m "Add port projects and new_port"`

---

### Task 3: `build_port`

**Files:**
- Create: `Ports/{ProcessRunner.cs,ReadElf.cs,PortBuilder.cs}`, `Ports/Dockerfile.default` (embedded resource); Modify: `Tools/PortTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.Tests/BuildTests.cs`, `HostTests.cs`, `tests/AnbernicMcp.DashboardTests/BuildTests.cs`

**Interfaces:**
- Consumes: `PortProject`
- Produces:
  - `record ProcessResult(int ExitCode, string Output)`, `interface IProcessRunner { Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> args, Action<string>? line, CancellationToken ct); }`
  - `record BinaryInfo(string File, string Machine, Version? MaxGlibc, IReadOnlyList<string> Needed)`
  - `static class ReadElf`: `BinaryInfo Parse(string file, string readelfOutput)`
  - `record BuildResult(bool Succeeded, string OutputTail, IReadOnlyList<BinaryInfo> Binaries, IReadOnlyList<string> MissingLibraries)`
  - `class PortBuilder(IProcessRunner)`: `static IReadOnlyList<string> ImageArgs(PortProject, string dockerfile)`, `static IReadOnlyList<string> RunArgs(PortProject, string? user)`, `Task<BuildResult> BuildAsync(PortProject, IProgress<TransferProgress>?, CancellationToken)`, `Task<IReadOnlyList<BinaryInfo>> InspectAsync(PortProject, CancellationToken)`; tool `build_port(name)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Run_args_cut_the_network_and_keep_spaces_whole()
{
    var p = new PortProject("mygame", @"C:\Users\Jo Ané\AnbernicPorts\mygame");
    Assert.Equal(new[] { "run", "--rm", "--platform", "linux/arm64", "--network", "none",
        "-e", "OUT=/port/package/mygame", "-v", p.Root + ":/port", "-w", "/port/source",
        "anbernic-port-mygame", "bash", "build.sh" }, PortBuilder.RunArgs(p, null));
}
[Fact] public void On_linux_the_build_runs_as_the_person()   // RunArgs(p, "1000:1000") holds "--user", "1000:1000" before the image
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
[Fact] public async Task Docker_not_running_is_reported()        // fake runner → ErrorKind.Unavailable, "start Docker"
[Fact] public async Task Missing_arm64_emulation_is_said()       // output "exec format error" → names the tonistiigi/binfmt command
[Fact] public async Task Crlf_build_script_is_refused()          // ErrorKind.Invalid, runner never called
// Docker-backed
[Fact] public async Task Builds_a_C_program_for_arm64()          // binary in package\<name>, Machine AArch64, MaxGlibc <= 2.35
[Fact] public async Task Compile_error_returns_the_tail()
```

- [ ] **Step 2: Run both filters.** Expected: FAIL.
- [ ] **Step 3: Implement.** Dockerfile is `source\Dockerfile` when present, else the default:

```dockerfile
FROM ubuntu:22.04
RUN apt-get update && apt-get install -y --no-install-recommends build-essential cmake pkg-config binutils libsdl2-dev
```

Image: `docker build --platform linux/arm64 -t anbernic-port-<name> -f <dockerfile> <source dir>`. Arguments go through `ProcessStartInfo.ArgumentList`. `user` is null on Windows and `$(id -u):$(id -g)` on Linux, so the built files are not root's. The emulation message gives `docker run --privileged --rm tonistiigi/binfmt --install arm64`. Inspect every ELF file under `package\<name>` with `readelf -h -d -V` inside the image. Missing = `Needed` minus `libs.aarch64\` minus `libc, libm, libdl, libpthread, librt, libstdc++, libgcc_s, ld-linux-aarch64, libSDL2-2.0` (with their sonames). Report progress per output line.
- [ ] **Step 4: Run the tests.** Expected: PASS.
- [ ] **Step 5: Commit.** `git commit -m "Add build_port"`

---

### Task 4: `check_port`

**Files:**
- Create: `Ports/{ScriptRules.cs,SubmissionRules.cs,PortChecker.cs}`, `Device/CardNames.cs`; Modify: `Games/InstallPlanner.cs`, `Tools/PortTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.Tests/{ScriptRulesTests,SubmissionRulesTests}.cs`, `HostTests.cs`, `tests/AnbernicMcp.DashboardTests/CheckPortTests.cs`

**Interfaces:**
- Consumes: `PortProject`, `PortScript.FolderOf`, `PortBuilder.InspectAsync`, `ICardReaders`, `PortCatalogue.GetAsync(ICardReader, CancellationToken)` (`.Ports`)
- Produces:
  - `internal static class CardNames`: `void Check(string name, string what)`, the body of `InstallPlanner.CheckName` moved here
  - `enum FindingLevel { Error, Warning, Info }`, `record Finding(FindingLevel Level, string Message)`
  - `static class ScriptRules`: `IReadOnlyList<Finding> Check(byte[] script, PortProject project)`
  - `static class SubmissionRules`: `IReadOnlyList<Finding> Check(PortProject project, IReadOnlyList<CataloguePort> catalogue)`
  - `class PortChecker(PortBuilder, ICardReaders, PortCatalogue)`: `Task<IReadOnlyList<Finding>> CheckAsync(PortProject, bool forSubmission, CancellationToken)`; tool `check_port(name, for_submission?)`

- [ ] **Step 1: Write the failing tests**, one per rule, each from a valid sample project with one thing broken:

```csharp
// Error: NoScript, Crlf, NotBash, GamedirElsewhere, NoLogTxt, TwoScripts, SymbolicLink (skip if the OS refuses to create one),
//        NamesDifferingOnlyInCase (skip on Windows), NameTheCardCannotHold (skip on Windows),
//        NotArm64, NeedsNewerGlibcThanMinGlibc
// Warning: LaunchedFileMissing (a ./name with no $ in it that is not in package\<name>),
//          GptkFileMissing, UnknownGptkKey, MissingLibrary, RuntimeNotOnHandheld, DockerUnavailableSoBinaryNotChecked,
//          MissingMinGlibc (empty, but the program needs more than 2.31),
//          OldNameLeft (the name in origin.txt still appears in the script, .gptk, port.json, gameinfo.xml or README.md)
[Fact] public void A_good_project_has_no_errors()
// SubmissionRules errors: missing port.json / README.md / screenshot / gameinfo.xml / licenses,
// screenshot not 640x480 (png and jpg), bad name, port.json "name" != "<name>.zip", items without script or folder,
// missing attr.title|desc|porter|genres, native without "aarch64" in arch, name or script already in the catalogue
[Fact] public void Submission_ends_with_the_testing_reminder()   // Info mentioning testing on several firmwares
// CheckPortTests, against the test dashboard
[Fact] public async Task Finds_the_runtime_on_the_card()
[Fact] public async Task Checks_over_the_cable_without_wifi()
[Fact] public async Task Unreachable_handheld_still_checks_the_project()   // one Warning: runtime and catalogue not checked
```

`HostTests`: the phrase for `check_port` is `it needs no Wi-Fi`.

- [ ] **Step 2: Run the filters.** Expected: FAIL.
- [ ] **Step 3: Implement.** Valid gptk keys: `a b x y l1 l2 l3 r1 r2 r3 start back guide up down left right` and `left_analog_*`, `right_analog_*`; other keys warn. `attr.runtime` (string or list, `.squashfs` added if absent) is looked up in `mmc/MUOS/PortMaster/libs/`. Image size is read from the PNG or JPEG header without a graphics library.
- [ ] **Step 4: Run the tests**, and `--filter-class "*InstallPlanTests"` for the moved name check. Expected: PASS.
- [ ] **Step 5: Commit.** `git commit -m "Add check_port"`

---

### Task 5: `plan_push_port`

**Files:**
- Create: `Ports/PortPusher.cs`, `Changes/CardRoom.cs`; Modify: `Changes/{DeviceWriter,UsbWriter}.cs`, `Games/InstallPlanner.cs`, `Tools/PortTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.DashboardTests/PushTests.cs`, `HostTests.cs`

**Interfaces:**
- Consumes: `PortProject`, `ScriptRules.Check`, `CardNames.Check`, `ICardReaders`, `CardLayout.GetCardsAsync`, `Menus.EnsureAsync(ApplyContext, CancellationToken)` and `PlanNotesAsync(bool, CancellationToken)`, `PendingChanges.AddAsync`, `context.Writer.StagedAsync`
- Produces:
  - `record WriteItem(DevicePath Destination, long Bytes, CopyStage Stage, Func<Stream> Open, bool KeepCopy = true)`
  - `static class CardRoom`: `Task CheckAsync(ICardReader reader, DeviceWriter writer, IReadOnlyList<(DevicePath Destination, long Bytes)> files, CancellationToken ct)` (`NoSpace`), the body of `InstallPlanner.CheckRoomAsync` moved here
  - `record PushedFile(string Sha256, long Bytes, DateTimeOffset? WifiModified)`, saved per relative path with the card in `<project>\push-state.json`
  - `class PortPusher(ICardReaders, CardLayout, DeviceWriter, Menus, PendingChanges)`: `Task<PlannedChange> PlanAsync(PortProject, string? card, CancellationToken)`; tool `plan_push_port(name, card?)`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task First_push_places_script_and_folder_and_leaves_metadata_on_the_pc()
[Fact] public async Task Nested_folders_are_created()                    // ports/mygame/libs.aarch64/libx.so
[Fact] public async Task Second_push_sends_only_what_changed()
[Fact] public async Task A_file_resized_on_the_handheld_is_sent_again()
[Fact] public async Task Conf_is_sent_only_when_missing_and_log_txt_never()
[Fact] public async Task Dot_files_are_left_out_and_listed()
[Fact] public async Task Crlf_script_two_scripts_or_wrong_gamedir_are_refused()
[Fact] public async Task Two_files_differing_only_in_case_are_refused()  // skip on Windows
[Fact] public async Task A_file_the_server_did_not_put_there_is_copied_to_the_pc_first()
[Fact] public async Task A_file_the_server_put_there_over_wifi_is_not_copied()
[Fact] public async Task Over_the_cable_a_replaced_file_is_always_copied()
[Fact] public async Task Over_the_cable_it_plans_and_applies_without_wifi_or_a_code()   // ThroughCable, CableRoute
[Fact] public async Task Not_applied_while_a_game_runs()
[Fact] public async Task Summary_reads_like_the_spec()   // "Push port mygame to mmc: 3 changed files (2.1 MB)"
```

`HostTests`: the phrase for `plan_push_port` is `it needs no Wi-Fi and no code`.

- [ ] **Step 2: Run with `--filter-class "*PushTests"`.** Expected: FAIL.
- [ ] **Step 3: Implement.** Card: `card` if given, else where `ports/<name>` exists, else `sdcard` when present, else `mmc`. Script → `ROMS/Ports/<file>`, `package\<name>\**` → `ports/<name>/**`; a destination takes the name already on the card, as `InstallPlanner` does. Send a file when it is absent, has no push state, its hash differs from push state, or its size on the card does. Script last (`CopyStage.Playlist`). `KeepCopy` is false only when this plan was read over Wi-Fi and the card's size and date equal the push state's `Bytes` and `WifiModified`. Both writers skip `backups.KeepAsync` for an item without `KeepCopy`; `UsbWriter` still records it in `existing`, which drives the swap. The footprint is the destinations; `verify` and `beforeMoving` recheck the PC files, the card files and `Menus`. After a successful apply save the state, with `WifiModified` read back when the change went over Wi-Fi and null when it went over the cable.
- [ ] **Step 4: Run the tests**, and `--filter-class "*Usb*"` and `"*Install*"` for the writers and the moved room check. Expected: PASS.
- [ ] **Step 5: Commit.** `git commit -m "Add plan_push_port"`

---

### Task 6: Button window and `press_buttons`

**Files:**
- Create: `Dashboard/DashboardRemote.cs`, `Remote/{MultipartFrame.cs,ButtonControl.cs}`, `Tools/ButtonTools.cs`, `tests/dashboard/{fake-muinput.c,mark-local-input.c,muscreen.sh}`; Modify: `Changes/PendingChanges.cs`, `tests/dashboard/{Dockerfile,entrypoint.sh}`, `DashboardFixture.cs`, `Registration.cs`, `Program.cs`
- Test: `tests/AnbernicMcp.Tests/MultipartFrameTests.cs`, `HostTests.cs`, `tests/AnbernicMcp.DashboardTests/ButtonTests.cs`

**Interfaces:**
- Produces:
  - on `DashboardClient`: `record InputState(IReadOnlyList<string> Buttons, bool Ready, bool LocalActive, bool Locked)`; `Task<InputState?> GetInputAsync(CancellationToken)` (null when Remote Controls is off); `Task SendButtonAsync(string button, bool pressed, CancellationToken)`; `Task ClearButtonsAsync(CancellationToken)` (`POST api/input/clear`); `Task<bool> IsRemoteViewPublicAsync(CancellationToken)`; `Task<Stream> OpenLiveAsync(CancellationToken)`
  - `record LiveFrame(bool Hidden, byte[]? Jpeg)`, `static Task<LiveFrame> MultipartFrame.ReadFirstAsync(Stream, CancellationToken)`
  - on `PendingChanges`: `PlannedChange AddWithoutWriting(string summary, IReadOnlyList<string> details, Func<CancellationToken, Task> verify, Func<CancellationToken, Task<string>> apply)`: a change that writes no file. It asks no route and no writer, its report names no way, and it expires, matches its summary and is used once like any other.
  - `class ButtonControl(DashboardClient, PendingChanges, TimeProvider)`: `Task<PlannedChange> PlanAsync(int minutes, CancellationToken)`, `Task<LiveFrame> PressAsync(IReadOnlyList<string> steps, CancellationToken)`, `Task<LiveFrame> FrameAsync(CancellationToken)`; tools `plan_button_control(minutes?)`, `press_buttons(steps)` (`Destructive = true`). A step is one button, or several joined by `+`; at most five steps a call.

- [ ] **Step 1: Check the handheld, with Yury, before building.** In Edge or Chrome, open Remote View: the picture is live, with no "could not show the live stream" banner. Press a button on the handheld: the page says its controls are paused. From the page, start AnbernicTrial from the Ports list. Add the three results to `port-trial.md`. No live picture, or the page does not pause → stop and ask: the design depends on both. Launching from the page fails → stop and ask before Task 6 goes on.
- [ ] **Step 2: Extend the test dashboard.** `muweb` gets `--screen-live /opt/fake/muscreen.sh --remote-input --local-priority`; environment switches `REMOTE=0`, `LIVE=0`, `PUBLIC=1` drop or add the matching flags. `muscreen.sh` prints `--muframe\r\nContent-Type: image/jpeg\r\nContent-Length: N\r\n\r\n<bytes>\r\n` (or `text/plain` with `hidden` when `/run/fake/hidden` exists). `fake-muinput` binds the datagram socket `/run/muinput/remote.sock` and appends each message to `/run/muinput/received.log`; `/run/muinput/remote.keys` lists the button names. `mark-local-input` writes the current `CLOCK_MONOTONIC` milliseconds to `/run/muinput/local_activity`.
- [ ] **Step 3: Write the failing tests**

```csharp
[Fact] public async Task No_window_no_press()                 // received.log empty
[Fact] public async Task One_button_presses_and_releases()    // "a 1", "a 0"
[Fact] public async Task A_combo_presses_both_then_releases() // "select 1","start 1","select 0","start 0"
[Fact] public async Task Window_ends_on_time()
[Fact] public async Task Hidden_screen_is_never_pressed()
[Fact] public async Task Local_use_closes_the_window()        // mark-local-input, then press → Refused; next call "no window"
[Fact] public async Task Local_use_between_presses_closes_the_window()
// mark-local-input, wait 3 s so the handheld would accept a press again → Refused, nothing new in received.log
[Fact] public async Task Losing_sight_of_the_buttons_closes_the_window()   // drop GET api/input for 3 s
[Fact] public async Task A_refused_release_is_followed_by_clear()          // 409 on the release → "clear"
[Fact] public async Task Lost_session_closes_the_window()     // restart muweb → NeedsUnlock, window closed
[Fact] public async Task Cancelled_press_still_releases()
[Fact] public async Task A_window_needs_the_code_even_with_the_cable_in()  // CableRoute, locked → NeedsUnlock on apply
[Fact] public async Task Without_wifi_the_plan_says_button_control_needs_it()
[Theory] [InlineData("lock")] [InlineData("volume")] [InlineData("a;b")]
public async Task Unknown_button_sends_nothing(string step)
[Fact] public async Task More_than_five_steps_are_refused()
[Theory] [InlineData("REMOTE=0","Remote Controls")] [InlineData("LIVE=0","Live")] [InlineData("PUBLIC=1","public")]
public async Task Plan_names_the_setting_to_change(string env, string word)
[Fact] public async Task Plan_is_refused_with_input_priority_off()
// system config/web/remote_local_priority = "0" → message names "Device Input Priority"
[Theory] [InlineData(0)] [InlineData(16)] public async Task Minutes_outside_1_to_15_are_refused(int minutes)
```

`Window_ends_on_time` uses a settable `TimeProvider`. `HostTests`: the phrase for `plan_button_control` is `also with the handheld on the USB cable`.

- [ ] **Step 4: Run the filters.** Expected: FAIL.
- [ ] **Step 5: Implement.**
  - Planning needs no unlock. Refuse when `GetInputAsync` is null, when `system` `config/web/remote_local_priority` reads `0`, or when the view is public (`GET api/screen?peek=1` without a session answers 200). Live (the `live` field of `GET api/screen`, which needs a session) is checked then if unlocked. `verify` calls `EnsureUnlockedAsync` and repeats every check.
  - Summary: `Let Claude press buttons on the handheld for 10 minutes`. Details: inside the window Claude can do anything the menus allow, including deleting files, without asking again; pressing a button on the handheld ends it; needs Wi-Fi and the code.
  - While the window is open, read `GetInputAsync` every 500 ms. Close on `LocalActive`, on a lost session, or when no reading has succeeded for 1.8 s. Closing sends `clear` and keeps the reason for the next `press_buttons`.
  - Validate every step before sending anything. For each: window open; read a live frame, and refuse when it is hidden or none comes; press all, wait 80 ms; in `finally` release all, and send `clear` if a release fails; wait 400 ms. After the last step wait 1 s and return a frame. A 409 closes the window.
- [ ] **Step 6: Run the tests.** Expected: PASS.
- [ ] **Step 7: Commit.** `git commit -m "Add button control"`

---

### Task 7: `port_status`

**Files:**
- Create: `Ports/PortMonitor.cs`; Modify: `Files/FileReader.cs`, `Tools/PortTools.cs`, `Registration.cs`
- Test: `tests/AnbernicMcp.DashboardTests/PortStatusTests.cs`, `HostTests.cs`

**Interfaces:**
- Consumes: `PortProjects`, `PortScript.FolderOf`, `DeviceState.ReadAsync` and `ReadDetailAsync`, `ICardReaders`, `DashboardReader`, `WifiCheck.AnswersAsync`, `ScreenCapture.CaptureAsync`, `ButtonControl.FrameAsync`
- Produces:
  - on `FileReader`: `Task<TextFile> ReadAsync(ICardReader reader, DevicePath path, int? tailLines, CancellationToken ct)`, which the existing `ReadAsync` now calls
  - `record PortStatus(bool? Running, IReadOnlyList<JsonElement> Samples, string Log, byte[]? Image, string ImageType, string? Note)`
  - `class PortMonitor(PortProjects, DeviceState, ICardReaders, DashboardClient, WifiCheck, FileReader, ScreenCapture, ButtonControl)`: `Task<PortStatus> ReadAsync(string name, CancellationToken)`; tool `port_status(name)` returning a text block and an image block

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Reports_running_when_the_status_names_the_port()   // the running object of Task 1
[Fact] public async Task Reports_not_running_in_the_menus()
[Fact] public async Task Returns_the_last_100_log_lines_masked()
[Fact] public async Task With_wifi_the_log_is_read_over_it_even_with_the_cable_in()
[Fact] public async Task Without_wifi_the_log_comes_over_the_cable_and_says_it_may_be_cut()   // Running is null
[Fact] public async Task Missing_log_is_said_not_thrown()
[Fact] public async Task Two_performance_samples_five_seconds_apart()
[Fact] public async Task Hidden_or_failed_picture_gives_a_note_instead()
[Fact] public async Task Locked_gives_a_note_instead_of_a_picture()
```

`HostTests`: the phrase for `port_status` is `what is running need Wi-Fi`.

- [ ] **Step 2: Run with `--filter-class "*PortStatusTests"`.** Expected: FAIL.
- [ ] **Step 3: Implement.** Running: `content.core` is `external` and `content.name` is the project's script without `.sh`. The play record is not read. Log: `ports/<folder>/log.txt` on the card that holds the port, over the dashboard when Wi-Fi answers. Image: a live frame (`image/jpeg`) when Live, else `ScreenCapture` (`image/png`).
- [ ] **Step 4: Run the tests**, and `--filter-class "*FileReaderTests"`. Expected: PASS.
- [ ] **Step 5: Commit.** `git commit -m "Add port_status"`

---

### Task 8: README and the end-to-end run

**Files:**
- Modify: `README.md`
- Create: `docs/superpowers/notes/stage2-handheld.md`

- [ ] **Step 1: Add the port section to `README.md`**: the new tools, project layout, `ANBERNIC_PORTS_DIR`, handheld settings (Remote Controls, Device Input Priority, Remote View Live and private), Docker with arm64 emulation on Linux, what works over the cable, and what a button window allows ("anything the menus allow"). Run `dotnet test`. Expected: PASS.
- [ ] **Step 2: Commit.** `git commit -m "Document port tools"`
- [ ] **Step 3: With Yury, on the handheld.** One engine-based port and one native port, each: `new_port`, `check_port`, build if native, push (one of them over the cable with Wi-Fi off), button window, launch, `port_status`, quit with select+start. In one window Yury presses a button: the next press is refused. Quitting failed once in the trial: if it fails here, try a longer hold than 80 ms. Record in `docs/superpowers/notes/stage2-handheld.md`.
