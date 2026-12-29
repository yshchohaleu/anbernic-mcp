# Anbernic MCP: Changes over USB Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** With the handheld on the USB cable, install, edit, restore and removal on the cards need no code.

**Architecture:** `apply_change` picks a way once per change: an `IChangeWriter`, either the dashboard one (`DeviceWriter`, as today) or a `UsbWriter`. Planners write only through it; all reading stays on the dashboard. The USB library sits in its own Windows project behind `IUsbCards`, so Core is tested against a stand-in card.

**Tech Stack:** C# / .NET 10, MediaDevices 2.0.0 (MTP, Windows only), `ModelContextProtocol`, `xunit.v3`, Testcontainers with the real 2606.0 dashboard in Docker.

**Spec:** `docs/superpowers/specs/2026-12-29-anbernic-mcp-usb-design.md`. Read it with this plan.

## Global Constraints

- Work on branch `usb-changes`, created from `main`.
- USB is used only when all hold: Windows; `ANBERNIC_USB` is not `off`; the device on the cable is made by `MustardOS`; its model equals the board name the dashboard shows in `system/device/config/board/name`, ignoring case; each card touched has the same capacity on both, within 8 MiB; every path is on `mmc` (SD1) or `sdcard` (SD2) and none is a link; both sides show every path alike.
- Part files are named `.anbernic-<change id>-<number>.part`. They are the only dot names the server writes.
- Never send over, or rename onto, a name that exists.
- A send stopped part way leaves a half file on the card that the dashboard shows but USB neither lists nor deletes (`docs/superpowers/notes/usb-handheld.md`). To remove a part file: delete it; if the dashboard still shows it, send one byte over its name and delete again.
- Over USB a folder is deleted only when empty. The one exception is the server's own `MUOS/anbernic-staging`.
- Without USB, behaviour is as today, apart from the two sentences of Task 2.
- `AnbernicMcp.Core` stays `net10.0`. MediaDevices is referenced only by `src/AnbernicMcp.Usb`. `dotnet publish src/AnbernicMcp -c Release -o publish` keeps working on both systems.
- Warnings are errors. Tests: `dotnet test --project <dir> --filter-class "*Name"`; everything: `dotnet test`. Docker Desktop must be running for `AnbernicMcp.DashboardTests`.
- The repository is public: no addresses, serial numbers or names of people in code, notes or test data. Commit by path. Do not push.

## Review Focus

1. The cable is pulled, or the handheld sleeps, between plan and apply: the code is asked for and the same plan still applies. (Task 6)
2. A USB copy is cut off and the same game is then installed over Wi-Fi: the part files are removed and the install succeeds. (Task 3)
3. A file on the card differs from the new one only in letter case: it is replaced, never doubled. (Task 4)
4. Long names with spaces, brackets and non-English letters arrive under exactly those names. (Task 4)
5. A folder to be removed has something in it that was not there when planned: it is kept and the answer says so. (Task 5)

---

### Task 1: Checks on the handheld (stop here if they fail)

Needs the person: handheld awake, on Wi-Fi, USB cable in, USB Function MTP, and one six-digit code.

**Files:**
- Create: `docs/superpowers/notes/usb-handheld.md`
- Throwaway, outside the repository: a console program, `net10.0-windows7.0`, referencing `MediaDevices` 2.0.0 and `src/AnbernicMcp.Core` (for `DashboardClient`).

**Produces:** the real values later tasks rely on: the device id, manufacturer, model, drive names and sizes as MediaDevices reports them, and the dashboard's model name and `mmc` size.

Library calls: `MediaDeviceManager.Instance.GetDevices()`, `device.Connect()`, `.DeviceId`, `.Manufacturer`, `.Model`, `.GetDrives()` (`Name`, `TotalSize`), `.GetDirectoryInfo(@"\SD1\...").EnumerateFileSystemInfos()`, `.CreateDirectory`, `.UploadFile(stream, path)`, `.Rename(path, newName)`, `.DeleteFile`, `.DeleteDirectory(path, recursive)`, `.Disconnect()`. Everything written goes under `mmc/anbernic-usb-test`.

- [ ] **Step 1: Branch** — `git switch -c usb-changes`.
- [ ] **Step 2: Record the values** listed under Produces.
- [ ] **Step 3: Check 1.** Upload `wifi.txt` over the dashboard; on a new USB connection it is listed with the same size. Remove it over the dashboard; on a new connection it is not listed. Send `.anbernic-check-0.part` over USB; the dashboard lists it with the same size.
- [ ] **Step 4: Check 2.** For `zip`, `bin`, `cue`, `m3u`, `sh`: send a part file, rename it to `test.<ext>`. Each shows under the new name, and only once, over USB and over the dashboard.
- [ ] **Step 5: Check 3.** Send a stream that throws `OperationCanceledException` after 10 MB. Record what the call does and what is left; then a new connection lists and sends normally.
- [ ] **Step 6: Check 4.** Ask the person to set the sleep timer to its shortest. Send 64 MB through a stream slowed to take twice that long. Record whether it completes; ask them to set the timer back.
- [ ] **Step 7: Clean up** the test folder and confirm over the dashboard that it is gone.
- [ ] **Step 8: Write the notes and commit them.** If check 1 or 2 failed, stop: the design goes back to the person. If 3 or 4 failed, say what happens and ask before going on.

```bash
git add docs/superpowers/notes/usb-handheld.md
git commit -m "Record the USB checks on the handheld" -- docs/superpowers/notes/usb-handheld.md
```

---

### Task 2: Every change goes through a way chosen at apply

**Files:**
- Create: `src/AnbernicMcp.Core/Changes/IChangeWriter.cs`, `src/AnbernicMcp.Core/Changes/IChangeRouter.cs`
- Modify: `Changes/PendingChanges.cs`, `Changes/DeviceWriter.cs`, `Registration.cs`, `Files/EditPlanner.cs`, `Games/InstallPlanner.cs`, `Saves/SaveBackups.cs`, `Removal/RemovalPlanner.cs` (all under `src/AnbernicMcp.Core`)
- Test: `tests/AnbernicMcp.Tests/PendingChangesTests.cs`; adjust the dashboard tests that construct these classes

**Interfaces:**
- Produces (namespace `AnbernicMcp.Changes`):

```csharp
public interface IChangeWriter : IAsyncDisposable
{
    Task EnsureReadyAsync(CancellationToken ct);
    Task ReplaceAsync(DevicePath file, byte[] content, CancellationToken ct);
    Task StagedAsync(string changeId, IReadOnlyList<WriteItem> items, Func<CancellationToken, Task> beforeMoving,
        IProgress<TransferProgress>? progress, CancellationToken ct);
    Task RemoveFileAsync(DevicePath file, CancellationToken ct);
    Task<bool> RemoveEmptyFolderAsync(DevicePath folder, CancellationToken ct);
}

public sealed record Route(IChangeWriter Writer, bool OverUsb, string? WhyNotUsb);

public interface IChangeRouter
{
    Task<Route> ChooseAsync(IReadOnlyList<DevicePath> footprint, CancellationToken ct);
}

public sealed class DashboardRoute(DeviceWriter writer) : IChangeRouter;   // always (writer, false, null)

public sealed record ApplyContext(string ChangeId, IProgress<TransferProgress>? Progress, IChangeWriter Writer);

// PendingChanges(TimeProvider time, IChangeRouter router); AddAsync replaces Add
Task<PlannedChange> AddAsync(string summary, IReadOnlyList<string> details, IReadOnlyList<DevicePath> footprint,
    Func<CancellationToken, Task> verify, Func<ApplyContext, CancellationToken, Task<string>> apply,
    CancellationToken ct);
```

- `DeviceWriter : IChangeWriter`: `EnsureReadyAsync` is `EnsureUnlockedAsync`; the two removals pass to the client; disposing does nothing.
- `Registration` registers `AddSingleton<IChangeRouter, DashboardRoute>()` (Task 6 replaces it) and plain `AddSingleton<PendingChanges>()`.
- Footprint, meaning every path the change writes or removes: install, the destinations not skipped; restore, the differing destinations; edit, the file; removal, its files and folders.
- Planners write and unlock only through `context.Writer`. `RemovalPlanner` calls `writer.EnsureReadyAsync` wherever it calls `EnsureUnlockedAsync` now, renewal included. Drop constructor parameters that become unused.
- The two sentences. `AddAsync` chooses a route, closes its writer and appends one detail line: `expected way: USB cable, no code needed`, or `expected way: Wi-Fi`, plus ` (not over USB: {why})` when `WhyNotUsb` is set. `ApplyAsync` appends to the result ` Done over the USB cable.` or ` Done over Wi-Fi.`, plus ` Not over USB: {why}.`
- `ApplyAsync` order: checks as now, choose, `EnsureReadyAsync`, `verify`, mark used, apply, close the writer. A `NeedsUnlock` with `WhyNotUsb` set gets ` Not over USB: {why}.` added. An `AnbernicException` from apply over USB gets ` It was being done over the USB cable.`

- [ ] **Step 1: Write the failing tests.** Replace the `_locked` lambda with a `Router` stub (settable `OverUsb`, `Why`, `Locked`; counts closed writers).

```csharp
[Fact] public async Task The_plan_says_which_way_it_expects_to_go()
{
    _router.OverUsb = true;
    Assert.Equal("expected way: USB cable, no code needed", (await Plan(Changes())).Details[^1]);
    _router.OverUsb = false; _router.Why = "the cable does not reach system";
    Assert.Equal("expected way: Wi-Fi (not over USB: the cable does not reach system)",
        (await Plan(Changes())).Details[^1]);
}

[Fact] public async Task The_way_is_chosen_again_when_applying()
{
    var changes = Changes();
    _router.OverUsb = true;
    var change = await Plan(changes);
    _router.OverUsb = false; _router.Locked = true;
    Assert.Equal(ErrorKind.NeedsUnlock, await Fails(() => Apply(changes, change)));
    Assert.Empty(_calls);
    _router.Locked = false;
    Assert.Equal("done Done over Wi-Fi.", await Apply(changes, change));
}

[Fact] public async Task The_writer_is_closed_after_planning_and_after_applying()
{
    var changes = Changes();
    var change = await Plan(changes);
    Assert.Equal(1, _router.Closed);
    await Apply(changes, change);
    Assert.Equal(2, _router.Closed);
}
```

- [ ] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.Tests --filter-class "*PendingChangesTests"`. Expected: build fails, `IChangeRouter` not found.
- [ ] **Step 3: Implement** the interfaces above and move the planners onto them.
- [ ] **Step 4: Run `dotnet test`.** Expected: all pass, after updating exact result strings and the `Details[^1]` assertion in `RemovalTests`.
- [ ] **Step 5: Commit** — `git commit -m "Write each change through a way chosen when it is applied"`, by path.

---

### Task 3: Part files

**Files:**
- Create: `src/AnbernicMcp.Core/Changes/PartFile.cs`
- Modify: `Changes/DeviceWriter.cs`, `Games/InstallPlanner.cs`, `Saves/SaveBackups.cs`
- Test: `tests/AnbernicMcp.DashboardTests/PartFileTests.cs`

**Interfaces:**
- Produces:
  - `static string PartFile.Name(string changeId, int number)` and `static bool PartFile.Is(string name)` (starts `.anbernic-`, ends `.part`).
  - `DeviceWriter.StagedAsync` and `ReplaceAsync` first remove part files in the card folders they are about to write to.
  - `Task<long> DeviceWriter.LeftoverBytesAsync(string card, IEnumerable<DevicePath> folders, CancellationToken ct)`: the staging folder plus part files in `folders`. `CheckRoomAsync` passes the destination folders.
  - `SaveBackups` never copies a part file.

- [ ] **Step 1: Write the failing tests** (part file = `.anbernic-0123456789ab-0.part`, three bytes):
  - `A_cut_off_usb_copy_does_not_stop_the_wifi_one`: with the part in `ROMS/PS`, install `d1.chd` there: the game arrives, the part is gone.
  - `An_edit_removes_part_files_beside_it`: `Assert.Null(await dashboard.ReadFileAsync(part))`.
  - `Part_files_count_as_room`: `Assert.Equal(3, await writer.LeftoverBytesAsync("mmc", [DevicePath.Of("mmc", "ROMS/PS")], Ct))`.
  - `Part_files_are_not_backed_up`: a part under `MUOS/save` is not in the manifest.
- [ ] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*PartFileTests"`. Expected: fails.
- [ ] **Step 3: Implement** as under Interfaces.
- [ ] **Step 4: Run the same command.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Clean up part files and never back them up"`, by path.

---

### Task 4: Copy over USB, against a stand-in card

**Files:**
- Create: `src/AnbernicMcp.Core/Usb/IUsbCards.cs`, `src/AnbernicMcp.Core/Changes/UsbWriter.cs`
- Create: `tests/AnbernicMcp.DashboardTests/ContainerUsb.cs`, `tests/AnbernicMcp.DashboardTests/UsbCopyTests.cs`

**Interfaces:**
- Produces (namespace `AnbernicMcp.Usb`):

```csharp
public sealed record UsbEntry(string Name, bool IsDirectory, long Bytes);

public interface IUsbHandheld
{
    Task<IUsbCards?> OpenAsync(CancellationToken ct);   // null when no handheld is on the cable
}

public sealed class NoUsb : IUsbHandheld;

/// One connection, open for one change. Every failure is an AnbernicException.
public interface IUsbCards : IAsyncDisposable
{
    string Manufacturer { get; }
    string Model { get; }
    long? Capacity(string card);                        // "mmc" is SD1, "sdcard" is SD2
    Task<IReadOnlyList<UsbEntry>?> ListAsync(DevicePath folder, CancellationToken ct);   // null: no folder
    Task CreateFolderAsync(DevicePath folder, CancellationToken ct);
    Task SendAsync(DevicePath file, Stream content, long length, IProgress<long>? sent, CancellationToken ct);
    Task RenameAsync(DevicePath item, string newName, CancellationToken ct);
    Task DeleteFileAsync(DevicePath file, CancellationToken ct);      // already gone is fine; a gone card is not
    Task DeleteEmptyFolderAsync(DevicePath folder, CancellationToken ct);
    Task DeleteStagingAsync(DevicePath folder, CancellationToken ct); // only MUOS/anbernic-staging
}
```

- `public sealed class UsbWriter(IUsbCards cards, DashboardClient client, BackupStore backups) : IChangeWriter` (`client` only reads). `EnsureReadyAsync` does nothing; disposing closes `cards`. `ReplaceAsync` and the two removals throw `NotSupportedException` until Task 5.
- `StagedAsync` follows "Install and restore" in the design, steps 1 to 5. Size is checked with `client.FindAsync` on the part file. Leftover part files are found over the dashboard, not over USB. Failure or cancellation before step 5: delete the part files (as in Global Constraints) and the folders this change made (5 minute limit: deleting a half file has taken 146 s), then `DeviceWriter.Untouched(e)`. Step 5 uses `CancellationToken.None`, in `CopyStage` order; delete, list to see it is gone, rename. A failure there: `The copy stopped part way through. {why} In place: …. Not in place: …. Now only on this PC, in {folder}: …. Plan it again; files that arrived are skipped.`
- Progress message: `Copying {name} over USB, do not unplug ({i} of {n})`.
- Any path off `mmc` and `sdcard` is `Refused`.

- `ContainerUsb : IUsbHandheld` acts on the container's `/mnt/mmc` and `/mnt/sdcard` through `ExecAsync`, so the dashboard sees what it does. It reports `MustardOS`, `RG40XX-H` and the capacities the dashboard lists; tests put `rg40xx-h` in the container's `system/device/config/board/name`. After a send that fails or is cancelled the half file stays on the card, but `ListAsync` does not show it and `DeleteFileAsync` leaves it, until something is sent over its name. It matches names ignoring case, refuses to send over a name or delete a folder with contents (`AnbernicException`), and throws `InvalidOperationException` on a rename onto a name. Hooks: `Plugged`, `Model`, `CapacityOffset`, `OpenFails`, `Before(string operation, DevicePath path)` (`list`, `create`, `send`, `rename`, `delete`), `Sent(byte[]) => byte[]`, `Listed(DevicePath, IReadOnlyList<UsbEntry>) => IReadOnlyList<UsbEntry>`, and `Log` of operations.

- [ ] **Step 1: Write `ContainerUsb` and the failing tests.** All use a client that was never unlocked.
  - `A_game_is_copied_without_the_code`: `d1.chd` (Data) and `Crash.m3u` (Playlist) into a new folder; contents match, no `.part` is left, `Log` renames `d1.chd` before `Crash.m3u`.
  - `A_replaced_file_is_on_the_PC_first`: `Assert.Equal("old", File.ReadAllText(Path.Combine(replacedFolder, "mmc", "ROMS", "PS", "a.chd")))`.
  - `A_name_in_other_case_is_replaced_not_doubled`: card has `A.CHD`, write `a.chd`; the folder lists exactly `a.chd`.
  - `A_long_non_English_name_arrives`: `Pokémon – ポケ (Disc 1) [v1.1].chd` and a 200-character name.
  - `A_failure_before_naming_changes_nothing` (theory: second send throws; `Sent` drops a byte; `beforeMoving` throws): old file intact, no `.part`, new folder gone, message starts `Nothing on the handheld was changed.`
  - `Cancelling_while_sending_cleans_up`: `OperationCanceledException`, same card checks.
  - `A_failure_between_delete_and_rename_says_where_the_old_file_is`: `Before` throws on `rename`; message contains `Now only on this PC` and the file is in the replaced folder.
  - `Leftovers_are_removed_first`: a part file and a staging folder are gone after the next copy.
- [ ] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*UsbCopyTests"`. Expected: fails, `UsbWriter` not found.
- [ ] **Step 3: Implement** `IUsbCards.cs` and `UsbWriter.StagedAsync`.
- [ ] **Step 4: Run the same command.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Copy files over USB under part names"`, by path.

---

### Task 5: Edit and removal over USB

**Files:**
- Modify: `src/AnbernicMcp.Core/Changes/UsbWriter.cs`
- Test: `tests/AnbernicMcp.DashboardTests/UsbEditRemoveTests.cs`

**Interfaces:**
- Consumes: `UsbWriter`, `ContainerUsb`, `IChangeRouter` (the tests use a stub that always returns a `UsbWriter`).
- `ReplaceAsync`: find over the dashboard (keeping the card's letter case), copy to the PC, remove part files beside it, create missing folders, send the part, compare its whole contents over the dashboard, delete, rename. Failure before the delete: as before naming. After it: `The edit stopped after the old file was removed. {why} The old file is on this PC in {folder}; the new one is on the card as {part name}. Plan it again.`
- `RemoveFileAsync` and `RemoveEmptyFolderAsync` refuse what `DashboardClient`'s refuse, with the same messages. The folder is listed over the dashboard first: `false` if anything is in it.

- [ ] **Step 1: Write the failing tests.**
  - `An_edit_goes_without_the_code`, including a file in a folder that does not exist yet.
  - `A_part_that_differs_is_not_put_in_place`: `Sent` changes a byte; the old contents remain, `ErrorKind.Refused`.
  - `A_removal_goes_without_the_code`: through `RemovalPlanner` and `PendingChanges`; files, then folders, gone.
  - `A_folder_with_something_new_in_it_is_kept`: a file added from `Before` as the last delete runs; the folder stays and the result says `Folders left in place`.
  - `Refuses_what_the_dashboard_refuses` (theory: `system`, `boot`, `usb`, `mmc/ROMS`): `ErrorKind.Refused`.
- [ ] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*UsbEditRemoveTests"`. Expected: fails.
- [ ] **Step 3: Implement** the three methods.
- [ ] **Step 4: Run the same command.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Edit and remove over USB"`, by path.

---

### Task 6: Choosing the way

**Files:**
- Create: `src/AnbernicMcp.Core/Changes/ChangeRouter.cs`
- Modify: `src/AnbernicMcp.Core/Registration.cs`
- Test: `tests/AnbernicMcp.DashboardTests/ChangeRouterTests.cs`

**Interfaces:**
- Produces: `public sealed class ChangeRouter(DashboardClient client, DeviceState state, BackupStore backups, DeviceWriter dashboard, IUsbHandheld usb) : IChangeRouter`.
- `Registration`: `TryAddSingleton<IUsbHandheld, NoUsb>()`, `AddSingleton<IChangeRouter, ChangeRouter>()`.
- Rules are in Global Constraints. Compare entries by presence, kind and, for files, size; not dates. Two USB entries with one name never agree. List each folder once per side.
- `WhyNotUsb`: null when nothing is on the cable; otherwise one of
  `the cable does not reach {root}`,
  `the device on the cable is a {model}, not this handheld`,
  `the card on the cable is not the one the dashboard shows ({card})`,
  `USB and Wi-Fi do not show {path} alike`,
  `the cable could not be used: {message}` (any exception but cancellation).
- A connection that will not be used is closed.

- [ ] **Step 1: Write the failing tests.**
  - `A_locked_dashboard_installs_over_the_cable`: through `InstallPlanner`; the result ends `Done over the USB cable.`
  - `Unplugged_after_planning_asks_for_the_code_and_keeps_the_plan`: `Plugged = false`, apply throws `NeedsUnlock`; unlock, apply the same change, it ends `Done over Wi-Fi.`
  - `Each_rule_sends_it_over_wifi` (theory, asserting `OverUsb == false` and the exact `WhyNotUsb`): unplugged (null); `Model = "RG35XX-H"`; `CapacityOffset = 9 MiB`; a `system` path; `Listed` changes a size; `Listed` repeats an entry; `OpenFails`.
  - `A_new_folder_is_alike_on_both`: `OverUsb` is true.
- [ ] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*ChangeRouterTests"`. Expected: fails.
- [ ] **Step 3: Implement** and register.
- [ ] **Step 4: Run `dotnet test`.** Expected: all pass.
- [ ] **Step 5: Commit** — `git commit -m "Use the cable when the handheld is on it"`, by path.

---

### Task 7: The Windows USB project, the switch and the words

**Files:**
- Create: `src/AnbernicMcp.Usb/AnbernicMcp.Usb.csproj`, `src/AnbernicMcp.Usb/MtpHandheld.cs`
- Modify: `Directory.Packages.props` (`MediaDevices` 2.0.0), `AnbernicMcp.slnx`, `src/AnbernicMcp/AnbernicMcp.csproj`, `src/AnbernicMcp/Program.cs`, `src/AnbernicMcp.Core/Settings.cs`, `tests/AnbernicMcp.Tests/AnbernicMcp.Tests.csproj`, `src/AnbernicMcp/Tools/DeviceTools.cs`, `src/AnbernicMcp/Tools/ChangeTools.cs`, `README.md`
- Test: `tests/AnbernicMcp.Tests/HostTests.cs`

**Interfaces:**
- Consumes: `IUsbHandheld`, `IUsbCards`.
- `Settings(Uri Url, string BackupDir, bool UseUsb)`; `UseUsb` is false only when `ANBERNIC_USB` is `off`, ignoring case.
- `AnbernicMcp.Usb`: `net10.0-windows7.0`, `EnableWindowsTargeting` true (so the solution still builds on Linux), `public sealed class MtpHandheld : IUsbHandheld`.
- Server and `AnbernicMcp.Tests`: on Windows only, `TargetFramework` `net10.0-windows7.0` (`Condition="$([MSBuild]::IsOSPlatform('Windows'))"`); the server then references `AnbernicMcp.Usb`. `Program.cs`, under `#if WINDOWS` and when `UseUsb`, registers `MtpHandheld` before `AddAnbernic`.

`MtpHandheld` rules:
- Candidates are devices whose id contains `VID_1D6B&PID_0100`; keep the first made by `MustardOS`, using the values from Task 1.
- Paths are `\SD1\…` and `\SD2\…`. `SendAsync` and `RenameAsync` check first that the name is free. `DeleteEmptyFolderAsync` never passes `recursive`.
- The stream given to `UploadFile` reports progress, throws when cancelled, and passes `Length`, `Position` and `Seek` through.
- A stopped send returns after about 30 s with an `AggregateException`: decide that it was cancelled from the token, not the exception.
- Library calls are blocking: run each on the thread pool. Give up after 5 minutes, or for a send after 5 minutes with nothing moving. Turn library errors into `AnbernicException(Unavailable, "The USB cable: …")`.

Words:
- `unlock` description, added: `Not needed for changes while the handheld is on the USB cable: call apply_change first, and ask for the code only when it says the handheld is locked.`
- README: optional USB Function MTP under "On the handheld"; no code with the cable in, do not unplug during a copy, and keep Idle Sleep off during a large one (untested) under "Using it"; `ANBERNIC_USB` in Settings; Linux always uses Wi-Fi.

- [ ] **Step 1: Write the failing test** in `HostTests`:

```csharp
[Theory]
[InlineData(null, true)] [InlineData("off", false)] [InlineData("OFF", false)] [InlineData("on", true)]
public void The_cable_can_be_turned_off(string? given, bool expected) =>
    Assert.Equal(expected, Settings.FromEnvironment(name => name == "ANBERNIC_USB" ? given : null).UseUsb);
```

- [ ] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.Tests --filter-class "*HostTests"`. Expected: build fails, no `UseUsb`.
- [ ] **Step 3: Implement** the project, wiring and words.
- [ ] **Step 4: Run `dotnet test`, then `dotnet publish src/AnbernicMcp -c Release -o publish`.** Expected: all pass; `publish\AnbernicMcp.exe` exists.
- [ ] **Step 5: Run the full tests on Linux.** In `mcr.microsoft.com/dotnet/sdk:10.0`, on a copy of the tree, as uid 1000 group 0, with the Docker socket mounted, `TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal`, and in the copy only `DashboardFixture.BaseUrl` pointed at the container's `IpAddress`, port 80. Expected: all pass. A `No answer from the handheld` after 15 s is the Docker route, not the code.
- [ ] **Step 6: Commit** — `git commit -m "Add the Windows USB route and say so"`, by path.

---

### Task 8: On the handheld

Needs the person, as in Task 1.

**Files:**
- Modify: `docs/superpowers/notes/usb-handheld.md`

- [ ] **Step 1:** Publish, and start a new Claude Code session so the new server is used.
- [ ] **Step 2: Cable in, never unlocked:** install a small made-up game, edit a text file, restore one save, remove the game. Each plan says `USB cable`, none asks for a code, the card holds what was said, no `.part` is left.
- [ ] **Step 3: Cable out:** plan and apply one edit: the code is asked for and it ends `Done over Wi-Fi.`
- [ ] **Step 4: Cable in, `ANBERNIC_USB=off`:** goes over Wi-Fi.
- [ ] **Step 5: Record** results and copy times in the notes and commit them by path. Do not test by pulling the cable.
