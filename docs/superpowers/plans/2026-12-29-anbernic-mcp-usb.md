# Anbernic MCP: The cards over USB Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** With the handheld on the USB cable, everything on the two cards works with Wi-Fi off and no code.

**Architecture:** Reading goes through `ICardReader` and writing through `IChangeWriter`, each with a dashboard way and a USB way, chosen per tool call. Wi-Fi checks on the USB way are a second opinion: asked when the dashboard answers, reported as not made when it does not. The USB library sits in its own Windows project behind `IUsbCards`, so Core is tested against a stand-in card.

**Tech Stack:** C# / .NET 10, MediaDevices 2.0.0 (MTP, Windows only), `ModelContextProtocol`, `xunit.v3`, Testcontainers with the real 2606.0 dashboard in Docker.

**Spec:** `docs/superpowers/specs/2026-12-29-anbernic-mcp-usb-design.md`. Read it with this plan.

**Where it stands:** Tasks 1 to 5 are done. They were written for the first design, which used the cable only for writing; Tasks 7 and 9 to 11 change parts of what they built.

## Global Constraints

- Work on branch `usb-changes`, created from `main`.
- The cable is used for a path only when all hold: Windows; `ANBERNIC_USB` is not `off`; the device on it is made by `MustardOS`; the path is on `mmc` (SD1) or `sdcard` (SD2). When the dashboard answers, also: the device's model equals the board name in `system/device/config/board/name`, ignoring case, and each card has the same capacity on both, within 8 MiB. When it does not, the maker is enough.
- A Wi-Fi check never holds a USB operation up: the dashboard has 3 seconds to answer each question, and a silent one is not asked again for 30 seconds. Only an answer that says no stops anything. Everything else is "not checked", and the person is told.
- Without the cable, behaviour is as today, apart from the two sentences of Task 2.
- Passwords and tokens are hidden whichever way a file is read.
- Part files are named `.anbernic-<change id>-<number>.part`, and a file set aside while its replacement takes its name `.anbernic-<change id>-<number>-<name>.old` (added after the final review). They are the only dot names the server writes.
- Never send over, or rename onto, a name that exists.
- A send stopped part way leaves a half file on the card that the dashboard shows but USB neither lists nor deletes (`docs/superpowers/notes/usb-handheld.md`). To remove it: delete it, send one byte over its name, delete again.
- Over USB a folder is deleted only when empty. The one exception is the server's own `MUOS/anbernic-staging`.
- `AnbernicMcp.Core` stays `net10.0`. MediaDevices is referenced only by `src/AnbernicMcp.Usb`. `dotnet publish src/AnbernicMcp -c Release -o publish` keeps working on both systems.
- Warnings are errors. Tests: `dotnet test --project <dir> --filter-class "*Name"` (a `*` only at either end; more classes as more arguments); everything: `dotnet test`. Docker Desktop must be running for `AnbernicMcp.DashboardTests`.
- The repository is public: no addresses, serial numbers or names of people in code, notes or test data. Commit by path. Do not push.

## Review Focus

1. Wi-Fi is off and the handheld's address does not answer: each USB call in a row answers within seconds, not after a long wait each time. (Task 9)
2. Wi-Fi drops in the middle of a change: cleanup still runs and the result says nothing untrue. (Task 10)
3. The cable is pulled during a long read: no part of a file is kept as a whole copy. (Task 8)
4. A name differs only in letter case, or has non-English letters: it is found over USB as over Wi-Fi. (Task 8)
5. Wi-Fi is off and no list of systems was ever kept: installing says to turn Wi-Fi on once, and writes nothing. (Task 9)

---

### Task 1: Checks on the handheld (stop here if they fail)

Needs the person: handheld awake, on Wi-Fi, USB cable in, USB Function MTP, and one six-digit code.

**Files:**
- Create: `docs/superpowers/notes/usb-handheld.md`
- Throwaway, outside the repository: a console program, `net10.0-windows7.0`, referencing `MediaDevices` 2.0.0 and `src/AnbernicMcp.Core` (for `DashboardClient`).

**Produces:** the real values later tasks rely on: the device id, manufacturer, model, drive names and sizes as MediaDevices reports them, and the dashboard's model name and `mmc` size.

Library calls: `MediaDeviceManager.Instance.GetDevices()`, `device.Connect()`, `.DeviceId`, `.Manufacturer`, `.Model`, `.GetDrives()` (`Name`, `TotalSize`), `.GetDirectoryInfo(@"\SD1\...").EnumerateFileSystemInfos()`, `.CreateDirectory`, `.UploadFile(stream, path)`, `.Rename(path, newName)`, `.DeleteFile`, `.DeleteDirectory(path, recursive)`, `.Disconnect()`. Everything written goes under `mmc/anbernic-usb-test`.

- [x] **Step 1: Branch** — `git switch -c usb-changes`.
- [x] **Step 2: Record the values** listed under Produces.
- [x] **Step 3: Check 1.** Upload `wifi.txt` over the dashboard; on a new USB connection it is listed with the same size. Remove it over the dashboard; on a new connection it is not listed. Send `.anbernic-check-0.part` over USB; the dashboard lists it with the same size.
- [x] **Step 4: Check 2.** For `zip`, `bin`, `cue`, `m3u`, `sh`: send a part file, rename it to `test.<ext>`. Each shows under the new name, and only once, over USB and over the dashboard.
- [x] **Step 5: Check 3.** Send a stream that throws `OperationCanceledException` after 10 MB. Record what the call does and what is left; then a new connection lists and sends normally.
- [x] **Step 6: Check 4.** Ask the person to set the sleep timer to its shortest. Send 64 MB through a stream slowed to take twice that long. Record whether it completes; ask them to set the timer back.
- [x] **Step 7: Clean up** the test folder and confirm over the dashboard that it is gone.
- [x] **Step 8: Write the notes and commit them.** If check 1 or 2 failed, stop: the design goes back to the person. If 3 or 4 failed, say what happens and ask before going on.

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

- [x] **Step 1: Write the failing tests.** Replace the `_locked` lambda with a `Router` stub (settable `OverUsb`, `Why`, `Locked`; counts closed writers).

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

- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.Tests --filter-class "*PendingChangesTests"`. Expected: build fails, `IChangeRouter` not found.
- [x] **Step 3: Implement** the interfaces above and move the planners onto them.
- [x] **Step 4: Run `dotnet test`.** Expected: all pass, after updating exact result strings and the `Details[^1]` assertion in `RemovalTests`.
- [x] **Step 5: Commit** — `git commit -m "Write each change through a way chosen when it is applied"`, by path.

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

- [x] **Step 1: Write the failing tests** (part file = `.anbernic-0123456789ab-0.part`, three bytes):
  - `A_cut_off_usb_copy_does_not_stop_the_wifi_one`: with the part in `ROMS/PS`, install `d1.chd` there: the game arrives, the part is gone.
  - `An_edit_removes_part_files_beside_it`: `Assert.Null(await dashboard.ReadFileAsync(part))`.
  - `Part_files_count_as_room`: `Assert.Equal(3, await writer.LeftoverBytesAsync("mmc", [DevicePath.Of("mmc", "ROMS/PS")], Ct))`.
  - `Part_files_are_not_backed_up`: a part under `MUOS/save` is not in the manifest.
- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*PartFileTests"`. Expected: fails.
- [x] **Step 3: Implement** as under Interfaces.
- [x] **Step 4: Run the same command.** Expected: PASS.
- [x] **Step 5: Commit** — `git commit -m "Clean up part files and never back them up"`, by path.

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

- [x] **Step 1: Write `ContainerUsb` and the failing tests.** All use a client that was never unlocked.
  - `A_game_is_copied_without_the_code`: `d1.chd` (Data) and `Crash.m3u` (Playlist) into a new folder; contents match, no `.part` is left, `Log` renames `d1.chd` before `Crash.m3u`.
  - `A_replaced_file_is_on_the_PC_first`: `Assert.Equal("old", File.ReadAllText(Path.Combine(replacedFolder, "mmc", "ROMS", "PS", "a.chd")))`.
  - `A_name_in_other_case_is_replaced_not_doubled`: card has `A.CHD`, write `a.chd`; the folder lists exactly `a.chd`.
  - `A_long_non_English_name_arrives`: `Pokémon – ポケ (Disc 1) [v1.1].chd` and a 200-character name.
  - `A_failure_before_naming_changes_nothing` (theory: second send throws; `Sent` drops a byte; `beforeMoving` throws): old file intact, no `.part`, new folder gone, message starts `Nothing on the handheld was changed.`
  - `Cancelling_while_sending_cleans_up`: `OperationCanceledException`, same card checks.
  - `A_failure_between_delete_and_rename_says_where_the_old_file_is`: `Before` throws on `rename`; message contains `Now only on this PC` and the file is in the replaced folder.
  - `Leftovers_are_removed_first`: a part file and a staging folder are gone after the next copy.
- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*UsbCopyTests"`. Expected: fails, `UsbWriter` not found.
- [x] **Step 3: Implement** `IUsbCards.cs` and `UsbWriter.StagedAsync`.
- [x] **Step 4: Run the same command.** Expected: PASS.
- [x] **Step 5: Commit** — `git commit -m "Copy files over USB under part names"`, by path.

---

### Task 5: Edit and removal over USB

**Files:**
- Modify: `src/AnbernicMcp.Core/Changes/UsbWriter.cs`
- Test: `tests/AnbernicMcp.DashboardTests/UsbEditRemoveTests.cs`

**Interfaces:**
- Consumes: `UsbWriter`, `ContainerUsb`, `IChangeRouter` (the tests use a stub that always returns a `UsbWriter`).
- `ReplaceAsync`: find over the dashboard (keeping the card's letter case), copy to the PC, remove part files beside it, create missing folders, send the part, compare its whole contents over the dashboard, delete, rename. Failure before the delete: as before naming. After it: `The edit stopped after the old file was removed. {why} The old file is on this PC in {folder}; the new one is on the card as {part name}. Plan it again.`
- `RemoveFileAsync` and `RemoveEmptyFolderAsync` refuse what `DashboardClient`'s refuse, with the same messages. The folder is listed over the dashboard first: `false` if anything is in it.

- [x] **Step 1: Write the failing tests.**
  - `An_edit_goes_without_the_code`, including a file in a folder that does not exist yet.
  - `A_part_that_differs_is_not_put_in_place`: `Sent` changes a byte; the old contents remain, `ErrorKind.Refused`.
  - `A_removal_goes_without_the_code`: through `RemovalPlanner` and `PendingChanges`; files, then folders, gone.
  - `A_folder_with_something_new_in_it_is_kept`: a file added from `Before` as the last delete runs; the folder stays and the result says `Folders left in place`.
  - `Refuses_what_the_dashboard_refuses` (theory: `system`, `boot`, `usb`, `mmc/ROMS`): `ErrorKind.Refused`.
- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*UsbEditRemoveTests"`. Expected: fails.
- [x] **Step 3: Implement** the three methods.
- [x] **Step 4: Run the same command.** Expected: PASS.
- [x] **Step 5: Commit** — `git commit -m "Edit and remove over USB"`, by path.

---

### Task 6: Checks on the handheld for reading (stop here if 1, 4 or 7 fail)

Needs the person: handheld awake, on Wi-Fi, USB cable in, USB Function MTP. No code is needed.

**Files:**
- Modify: `docs/superpowers/notes/usb-handheld.md`
- Throwaway, outside the repository: a console program as in Task 1.

**Produces:** how MediaDevices reports listings, dates (`LastWriteTime`, and its time zone), sizes (`Length`) and free space (`AvailableFreeSpace`), which Tasks 8 and 12 use. Everything written goes under `mmc/anbernic-usb-test`.

- [x] **Step 1: Check 1.** The `ROMS` folder with the most entries, over USB and over Wi-Fi: same names and sizes. Record how long each takes.
- [x] **Step 2: Checks 2 and 3.** One file's date on both sides, and each card's free space on both.
- [x] **Step 3: Check 4.** Send 10 MB of random bytes; download it on the same connection and on a new one; compare hashes. If only a new connection is right, Task 10 opens one for each check.
- [x] **Step 4: Check 5.** Walk both cards over Wi-Fi and count entries marked as links.
- [x] **Step 5: Check 6.** In a test folder, stop a send as in Task 1. List the folder over USB; delete the folder over USB; record what the dashboard then shows. Clear the half file as under Global Constraints.
- [x] **Step 6: Check 7.** Ask the person to play a game that saves, save, and quit. On a new connection the save is listed with the dashboard's size.
- [x] **Step 7: Check 8.** Ask the person to turn Wi-Fi off on the handheld. List and download over USB. Time one dashboard request until it fails. Ask them to turn Wi-Fi on.
- [x] **Step 8: Clean up, write the notes, commit them.** If 1, 4 or 7 failed, stop: the design goes back to the person. If another did not come out as the design expects, say what happens and ask before going on.

```bash
git add docs/superpowers/notes/usb-handheld.md
git commit -m "Record the USB reading checks" -- docs/superpowers/notes/usb-handheld.md
```

---

### Task 7: One door for reading

No behaviour changes.

**Files:**
- Create: `src/AnbernicMcp.Core/Reading/ICardReader.cs`, `Reading/DashboardReader.cs`
- Modify: every Core class that reads card files through `DashboardClient` (`Changes/BackupStore.cs`, `Changes/DeviceWriter.cs`, `Changes/PendingChanges.cs`, `Changes/IChangeRouter.cs`, `Device/CardLayout.cs`, `Files/`, `Games/`, `Saves/`, `Removal/`), `Registration.cs`, `src/AnbernicMcp/Tools/FileTools.cs`, `DeviceTools.cs`
- Test: `tests/AnbernicMcp.DashboardTests/ReadingTests.cs`; adjust the tests that construct these classes

**Interfaces:**
- Produces (namespace `AnbernicMcp.Reading`):

```csharp
public interface ICardReader : IAsyncDisposable
{
    bool OverUsb { get; }
    Task<IReadOnlyList<string>> CardsAsync(CancellationToken ct);              // "mmc", "sdcard"
    Task<Listing?> BrowseAsync(DevicePath folder, CancellationToken ct);
    Task DownloadAsync(DevicePath file, Stream destination, CancellationToken ct, IProgress<long>? received = null);
    Task<byte[]> ReadStartAsync(DevicePath file, int maxBytes, CancellationToken ct);
    Task<byte[]> ReadTailAsync(DevicePath file, int maxBytes, CancellationToken ct);
}

public static class CardReading   // as DashboardClient does them today
{
    public static Task<FileEntry?> FindAsync(this ICardReader reader, DevicePath path, CancellationToken ct);
    public static Task<byte[]> Sha256Async(this ICardReader reader, DevicePath file, CancellationToken ct);
}

public interface ICardReaders
{
    Task<ICardReader> OpenAsync(CancellationToken ct);                  // the best way now
    Task<ICardReader> OpenAsync(bool overUsb, CancellationToken ct);    // the way a plan was read
}

public sealed class DashboardReader(DashboardClient client) : ICardReader;
public sealed class DashboardReaders(DashboardClient client) : ICardReaders;
```

- `ApplyContext(string ChangeId, IProgress<TransferProgress>? Progress, IChangeWriter Writer, ICardReader Reader, bool OverUsb)`; `verify` takes it too: `Func<ApplyContext, CancellationToken, Task>`.
- `PendingChanges(TimeProvider time, IChangeRouter router, ICardReaders readers)`; `AddAsync` gains `bool readOverUsb` after `footprint`; `ApplyAsync` opens `readers.OpenAsync(readOverUsb)` and disposes it.
- `IChangeRouter.ChooseAsync(IReadOnlyList<DevicePath> footprint, bool readOverUsb, CancellationToken ct)`.
- The reader is the first parameter of: `CardLayout.GetCardsAsync` and `LocateAsync`, `Catalogues.AssignAsync`, `BiosInspector.CheckAsync`, `PortCatalogue.GetAsync`, `BackupStore.KeepAsync` and `KeepAsAsync`, `DeviceWriter.LeftoverBytesAsync`. `BackupStore` loses its client.
- Planners, `FileReader`, `SaveBackups`, `GameCheck` and the two tools take `ICardReaders` and open one reader per call.

- [x] **Step 1: Write the failing test** `Card_files_are_read_only_through_the_reader`: the classes get a client whose handler throws on any request for `api/files`, the readers get a normal one; planning an install, an edit, a removal and a restore, reading a file, checking a game and backing up all succeed.
- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*ReadingTests"`. Expected: build fails, `ICardReaders` not found.
- [x] **Step 3: Implement** the interfaces above and move every card read onto them. `DeviceWriter` writes through the client as before.
- [x] **Step 4: Run `dotnet test`.** Expected: all pass.
- [x] **Step 5: Commit** — `git commit -m "Read the cards through one door"`, by path.

---

### Task 8: Reading over the cable

**Files:**
- Create: `src/AnbernicMcp.Core/Reading/UsbReader.cs`
- Modify: `src/AnbernicMcp.Core/Usb/IUsbCards.cs`, `tests/AnbernicMcp.DashboardTests/ContainerUsb.cs`
- Test: `tests/AnbernicMcp.DashboardTests/UsbReadTests.cs`

**Interfaces:**
- `UsbEntry(string Name, bool IsDirectory, long Bytes, DateTimeOffset Modified)`.
- `IUsbCards` gains `long? FreeBytes(string card)` and `Task DownloadAsync(DevicePath file, Stream destination, IProgress<long>? received, CancellationToken ct)`; a file that is not there is `NotFound`.
- `public sealed class UsbReader(Func<CancellationToken, Task<IUsbCards?>> open, ICardReader others) : ICardReader`: `mmc` and `sdcard` over USB, every other storage through `others`. It opens on first use and closes on dispose. No handheld: `Unavailable`, `The handheld is no longer on the USB cable. Plan it again.`
- A USB listing: `Protected` false, `TotalBytes` the capacity, `FreeBytes` the free space, no links. `ReadStartAsync` and `ReadTailAsync` download the whole file and keep the part asked for.
- `ContainerUsb` reports dates and free space from the container, and calls `Before` with `download`.

- [x] **Step 1: Write the failing tests.** `others` is a `DashboardReader` over a client that gets no answer, unless said.
  - `Lists_and_finds_like_the_dashboard`: names, sizes, dates (to the second) and free space equal a live `DashboardReader`'s; `FindAsync` of the name in other case, and of a non-English name, returns it.
  - `A_secret_is_masked`: `FileReader` on a config with a password shows `********`.
  - `The_end_of_a_log_is_read`: `tail_lines: 2` returns the last two lines of a file over 100 KB.
  - `Other_storages_stay_on_the_dashboard`: browsing `system` with a live `others` works and `Before` is not called.
  - `Pulled_before_use_says_to_plan_again`.
  - `A_download_cut_off_keeps_no_copy`: `Before` throws on `download`; `BackupStore.KeepAsync` leaves no file under the final name.
- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*UsbReadTests"`. Expected: fails, `UsbReader` not found.
- [x] **Step 3: Implement.**
- [x] **Step 4: Run the same command.** Expected: PASS.
- [x] **Step 5: Commit** — `git commit -m "Read the cards over USB"`, by path.

---

### Task 9: Wi-Fi as a second opinion

**Files:**
- Create: `src/AnbernicMcp.Core/Reading/WifiCheck.cs`, `Changes/Menus.cs`
- Modify: `Device/DeviceState.cs`, `Games/Catalogues.cs`, `Games/GameCheck.cs`, `Saves/SaveBackups.cs`, `Files/EditPlanner.cs`, `Removal/RemovalPlanner.cs`, `Changes/PendingChanges.cs`, `Changes/IChangeWriter.cs`, `Registration.cs`, `src/AnbernicMcp/Tools/DeviceTools.cs`, `Tools/SaveTools.cs`
- Test: `tests/AnbernicMcp.DashboardTests/WifiTests.cs`

**Interfaces:**
- `public sealed record Answer(bool Asked, string? No);`
- `public sealed class WifiCheck(DashboardClient client, TimeProvider time)`: `Task<bool> AnswersAsync(CancellationToken ct)` (3 s; silence remembered 30 s) and `Task<Answer> AskAsync(Func<CancellationToken, Task<string?>> question, CancellationToken ct)`. The question returns why not, or null. A dashboard that does not answer, or a question that throws for any reason but the caller cancelling, gives `Asked: false`.
- `DeviceState.WhyNotInMenusAsync(ct)`: the two refusals of `EnsureInMenusAsync` as text, or null; it still throws when the status is not updating.
- `public sealed class Menus(DeviceState state, WifiCheck wifi)`, `Task EnsureAsync(ApplyContext context, CancellationToken ct)`: over Wi-Fi, `EnsureInMenusAsync` as today; over USB, asks, refuses on a no, and otherwise adds `that no game is running` to `context.NotChecked`.
- `ApplyContext` gains `ISet<string> NotChecked`; `IChangeWriter` gains `bool WifiMissed` (false for `DeviceWriter`). `ApplyAsync` adds `that the files are as the cable showed them` when `WifiMissed`, and appends to the result ` Wi-Fi did not answer, so it was not checked {items, joined by " or "}.`
- A plan for an edit, removal or restore read over USB with no answer gets the detail line `Wi-Fi does not answer: it cannot be checked that no game is running`.
- `Catalogues.CoresAsync`: from the dashboard when it answers, and kept as `<backup folder>/cache/core.json`; else the kept one; else `Unavailable`, `The list of systems has not been fetched from the handheld yet. Turn on Wi-Fi once.`
- `BackupManifest.GameWasRunning` and `BackupInfo.GameWasRunning` become `bool?`, null when it could not be told. `backup_saves` then warns `It could not be checked that no game was running, so its latest progress may be missing.`
- `GameReport.Model` and `Version` become `string?`. `device_status` with no answer and a cable gives cards, free space and the three folders, leaves the rest null and warns `Wi-Fi did not answer: battery, versions and what is running are not known.` With neither, the error is as today.

- [x] **Step 1: Write the failing tests.**
  - `Silence_is_found_out_in_seconds_and_remembered`: a handler that never answers; `AnswersAsync` is false in under 5 s, a second call makes no request, and after 31 s on a test clock it asks again.
  - `A_running_game_stops_a_usb_change_only_when_Wi_Fi_can_say_so` (theory): running → `Refused`; no answer → goes on and `NotChecked` holds the item; status not updating → goes on over USB, `Unavailable` over Wi-Fi.
  - `The_list_of_systems_is_kept`: fetched once, then read with no answer; with none kept, the message above.
  - `A_backup_with_no_answer_says_it_could_not_tell`: `Assert.Null(backup.GameWasRunning)`; an old manifest with `false` still lists.
- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*WifiTests"`. Expected: fails, `WifiCheck` not found.
- [x] **Step 3: Implement.**
- [x] **Step 4: Run `dotnet test`.** Expected: all pass.
- [x] **Step 5: Commit** — `git commit -m "Let no Wi-Fi check hold up the cable"`, by path.

---

### Task 10: The USB writer checks over the cable

**Files:**
- Modify: `src/AnbernicMcp.Core/Changes/UsbWriter.cs`
- Test: `tests/AnbernicMcp.DashboardTests/UsbOfflineWriteTests.cs`; adjust `UsbCopyTests.cs`, `UsbEditRemoveTests.cs`

**Interfaces:**
- `UsbWriter(IUsbCards cards, WifiCheck wifi, DashboardClient client, BackupStore backups)`. It finds, copies and compares through a `UsbReader` over `cards`.
- Each size, contents, gone and empty check is made over USB first, then asked of Wi-Fi with `AskAsync`. A no is treated as USB saying so. No answer sets `WifiMissed`.
- Removing leftovers takes the part files USB lists, and those Wi-Fi lists when it answers. A part whose send failed or was cancelled is removed by name whether or not anything lists it: delete, send one byte over it, delete. No clean-up stops because Wi-Fi is silent.

- [x] **Step 1: Write the failing tests**, with a client that gets no answer unless said. Assert card contents through `DashboardFixture`.
  - `Copy_edit_and_removal_work`, and each sets `WifiMissed`.
  - `A_stopped_send_is_cleared_with_no_answer`: the second send fails; no `.part` is left and the new folder is gone.
  - `Wi_Fi_dropping_during_a_removal_misreports_nothing`: the client stops answering after the first delete; the result lists every file as removed.
  - `A_folder_the_cable_lists_as_not_empty_is_kept`.
  - `Wi_Fi_seeing_more_than_the_cable_keeps_the_folder` (live client, `Lose`).
- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*UsbOfflineWriteTests"`. Expected: fails.
- [x] **Step 3: Implement.**
- [x] **Step 4: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*UsbOfflineWriteTests" "*UsbCopyTests" "*UsbEditRemoveTests"`. Expected: PASS.
- [x] **Step 5: Commit** — `git commit -m "Check USB writes over the cable"`, by path.

---

### Task 11: Choosing the way

**Files:**
- Create: `src/AnbernicMcp.Core/Changes/Cable.cs`, `Changes/ChangeRouter.cs`, `Reading/CableReaders.cs`
- Modify: `src/AnbernicMcp.Core/Registration.cs`
- Test: `tests/AnbernicMcp.DashboardTests/ChangeRouterTests.cs`

**Interfaces:**
- `public sealed class Cable(IUsbHandheld usb, DashboardClient client, WifiCheck wifi)`: `Task<(IUsbCards? Cards, string? WhyNot)> OpenAsync(CancellationToken ct)`, applying the rules under Global Constraints. A connection not used is closed. `(null, null)` when nothing is on the cable.
- `public sealed class CableReaders(Cable cable, DashboardClient client) : ICardReaders`: a `UsbReader` when the cable may be used, else a `DashboardReader`. `OpenAsync(overUsb: true)` with no usable cable is `Unavailable` with the `plan it again` message.
- `public sealed class ChangeRouter(Cable cable, DashboardClient client, WifiCheck wifi, BackupStore backups, DeviceWriter dashboard) : IChangeRouter`.
- A footprint path off `mmc` and `sdcard` uses the dashboard. When Wi-Fi answers, every other footprint path, part files aside, must show alike on both (there or not, file or folder, a file's size) and be no link. If not: a plan read over USB is `Refused` (`USB and Wi-Fi do not show {path} alike. Replug the cable, then plan it again.`, or `{path} is a link, which only Wi-Fi can tell. Unplug the cable and plan it again.`), and a plan read over Wi-Fi goes over Wi-Fi.
- `WhyNotUsb` is one of: `the cable does not reach {root}`, `the device on the cable is a {model}, not this handheld`, `the card on the cable is not the one the dashboard shows ({card})`, `USB and Wi-Fi do not show {path} alike`, `{path} is a link`, `the cable could not be used: {message}`.
- `Registration`: `TryAddSingleton<IUsbHandheld, NoUsb>()`; `ChangeRouter` and `CableReaders` replace `DashboardRoute` and `DashboardReaders`.

- [x] **Step 1: Write the failing tests.**
  - `Installing_needs_neither_Wi_Fi_nor_the_code`: cores kept, client with no answer; through `InstallPlanner`; the result ends with `Done over the USB cable.` and the not-checked sentence.
  - `Each_rule_sends_it_over_wifi` (theory, asserting the exact `WhyNotUsb`): unplugged (null); `Model = "RG35XX-H"`; `CapacityOffset = 9 MiB`; a `system` path; `OpenFails`.
  - `With_no_answer_the_maker_is_enough`: another `Model` is used; another `Manufacturer` is not.
  - `Pulled_after_planning_says_to_plan_again` (read over USB, nothing written).
  - `Plugged_in_after_planning_needs_no_code` (read over Wi-Fi; ends `Done over the USB cable.`).
  - `A_difference_between_the_two_stops_the_change`: `Listed` changes a size; `ErrorKind.Refused`.
- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*ChangeRouterTests"`. Expected: fails.
- [x] **Step 3: Implement** and register.
- [x] **Step 4: Run `dotnet test`.** Expected: all pass.
- [x] **Step 5: Commit** — `git commit -m "Use the cable when the handheld is on it"`, by path.

---

### Task 12: The Windows USB project, the switch and the words

**Files:**
- Create: `src/AnbernicMcp.Usb/AnbernicMcp.Usb.csproj`, `src/AnbernicMcp.Usb/MtpHandheld.cs`
- Modify: `Directory.Packages.props` (`MediaDevices` 2.0.0), `AnbernicMcp.slnx`, `src/AnbernicMcp/AnbernicMcp.csproj`, `src/AnbernicMcp/Program.cs`, `src/AnbernicMcp.Core/Settings.cs`, `tests/AnbernicMcp.Tests/AnbernicMcp.Tests.csproj`, `src/AnbernicMcp/Tools/DeviceTools.cs`, `Tools/ChangeTools.cs`, `Tools/FileTools.cs`, `README.md`
- Test: `tests/AnbernicMcp.Tests/HostTests.cs`

**Interfaces:**
- Consumes: `IUsbHandheld`, `IUsbCards`, and the Task 6 notes.
- `Settings(Uri Url, string BackupDir, bool UseUsb)`; `UseUsb` is false only when `ANBERNIC_USB` is `off`, ignoring case.
- `AnbernicMcp.Usb`: `net10.0-windows7.0`, `EnableWindowsTargeting` true (so the solution still builds on Linux), `public sealed class MtpHandheld : IUsbHandheld`.
- Server and `AnbernicMcp.Tests`: on Windows only, `TargetFramework` `net10.0-windows7.0` (`Condition="$([MSBuild]::IsOSPlatform('Windows'))"`); the server then references `AnbernicMcp.Usb`. `Program.cs`, under `#if WINDOWS` and when `UseUsb`, registers `MtpHandheld` before `AddAnbernic`.

`MtpHandheld` rules:
- Candidates are devices whose id contains `VID_1D6B&PID_0100`; keep the first made by `MustardOS`.
- Paths are `\SD1\…` and `\SD2\…`. `SendAsync` and `RenameAsync` check first that the name is free. `DeleteEmptyFolderAsync` never passes `recursive`. `DeleteFileAsync` refuses a folder. In the three deletes, what is already gone is fine.
- Dates, sizes, free space and reading back are as the Task 6 notes found them.
- The stream given to `UploadFile` reports progress, throws when cancelled, and passes `Length`, `Position` and `Seek` through. So does the one given to `DownloadFile`, for progress and cancelling.
- A stopped send returns after about 30 s with an `AggregateException`: decide that it was cancelled from the token, not the exception.
- Library calls block: run each on the thread pool. Give up after 5 minutes, or for a copy after 5 minutes with nothing moving. Turn library errors into `AnbernicException(Unavailable, "The USB cable: …")`.

Words:
- `unlock`, added: `Not needed while the handheld is on the USB cable: call apply_change first, and ask for the code only when it says the handheld is locked.`
- `list_files`, `read_file`, `device_status`, added: what needs Wi-Fi (`system`, `boot`, `usb`; battery and what is running).
- README: optional USB Function MTP under "On the handheld"; under "Using it": neither Wi-Fi nor the code is needed with the cable in, what is not checked without Wi-Fi (a running game above all), do not unplug during a copy, keep Idle Sleep off during a large one (untested); `ANBERNIC_USB` in Settings; Linux always uses Wi-Fi.

- [x] **Step 1: Write the failing test** in `HostTests`:

```csharp
[Theory]
[InlineData(null, true)] [InlineData("off", false)] [InlineData("OFF", false)] [InlineData("on", true)]
public void The_cable_can_be_turned_off(string? given, bool expected) =>
    Assert.Equal(expected, Settings.FromEnvironment(name => name == "ANBERNIC_USB" ? given : null).UseUsb);
```

- [x] **Step 2: Run** `dotnet test --project tests/AnbernicMcp.Tests --filter-class "*HostTests"`. Expected: build fails, no `UseUsb`.
- [x] **Step 3: Implement** the project, wiring and words.
- [x] **Step 4: Run `dotnet test`, then `dotnet publish src/AnbernicMcp -c Release -o publish`.** Expected: all pass; `publish\AnbernicMcp.exe` exists.
- [x] **Step 5: Run the full tests on Linux.** In `mcr.microsoft.com/dotnet/sdk:10.0`, on a copy of the tree, as uid 1000 group 0, with the Docker socket mounted, `TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal`, and in the copy only `DashboardFixture.BaseUrl` pointed at the container's `IpAddress`, port 80. Expected: all pass. A `No answer from the handheld` after 15 s is the Docker route, not the code.
- [x] **Step 6: Commit** — `git commit -m "Add the Windows USB way and say so"`, by path.

---

### Task 13: On the handheld

Needs the person.

**Files:**
- Modify: `docs/superpowers/notes/usb-handheld.md`

- [x] **Step 1:** Publish, and start a new Claude Code session so the new server is used. With Wi-Fi on, run `check_game` once, so the list of systems is kept.
- [ ] **Step 2: Cable in, Wi-Fi off on the handheld, never unlocked:** list and read files, back up the saves, install a small made-up game, edit a text file, restore one save, remove the game. Each plan says `USB cable`, none asks for a code, each result says what was not checked, the card holds what was said, no `.part` is left, and no call waits noticeably.
- [x] **Step 3: Cable in, Wi-Fi on:** one edit; nothing is reported as not checked. With a game running, an edit is refused.
- [x] **Step 4: Cable out:** plan and apply one edit: the code is asked for and it ends `Done over Wi-Fi.`
- [x] **Step 5: Cable in, `ANBERNIC_USB=off`:** goes over Wi-Fi.
- [x] **Step 6: Record** results and copy times in the notes and commit them by path. Do not test by pulling the cable.
