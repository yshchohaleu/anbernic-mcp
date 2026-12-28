# Anbernic MCP: Removing Files Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Remove files and folders from the handheld's cards, approved first, with a copy kept on the PC unless the person asks to skip it.

**Architecture:** A new `RemovalPlanner` in Core plans a removal into the existing `PendingChanges`; `apply_change` carries it out: check, copy, check again, delete file by file, then delete folders only once empty. The dashboard client gains two narrow removal calls, and `BackupStore` gains the `removed\` copies.

**Tech Stack:** C# / .NET 10, `ModelContextProtocol`, `xunit.v3`, Testcontainers with the real 2606.0 dashboard in Docker.

**Spec:** `docs/superpowers/specs/2026-12-28-anbernic-mcp-removal-design.md`. Read it with this plan.

## Global Constraints

- Work on branch `remove-files`, created from `stage1-setup-tools`.
- Removal works on `mmc`, `sdcard` and `usb` only. Nothing is removed from `system` or `boot`.
- Refused, ignoring letter case: the card itself; a folder directly at the top of a card; a folder directly inside `MUOS`; a name starting with a dot. Hidden items inside a named folder go with it.
- Summary lines, exactly: `Remove 5 files (600 MB) from mmc, keeping a copy on this PC: ...` and `Remove 5 files (600 MB) from mmc, NO COPY KEPT: ...`. At most 200 characters (`PendingChanges.Clamp`).
- The plan lists up to 500 files one by one.
- Copies go to `<backup dir>\removed\<date-time>\<root>\<path>`.
- Nothing is removed that the plan did not cover, or, when a copy was asked for, without a finished copy.
- Only `apply_change` changes the handheld. It runs with the handheld in its menus and nothing running.
- Warnings are errors. Tests: `dotnet test --project <dir> --filter-class "*Name"`. Docker Desktop must be running for `AnbernicMcp.DashboardTests`.
- Commit by path. Leave `docs/superpowers/notes/` uncommitted.

## Review Focus

1. A folder named with a trailing slash (`ROMS/PS/Game/`): the same folder, not an error. (Task 3)
2. The same thing named twice, or a folder and a file inside it: counted, copied and removed once. (Task 3)
3. Two names that would be one file on the PC (`a:b` and `a_b`, `x` and `x.partial`): each gets its own copy. (Task 2)
4. A file written into a named folder while the removal is under way: it is not removed, and the answer says so. (Task 4)
5. The backup folder cannot be written: nothing is removed, and the message says nothing changed. (Task 4)

---

### Task 1: Removal rules and dashboard calls

**Files:**
- Modify: `src/AnbernicMcp.Core/Device/DevicePath.cs`, `src/AnbernicMcp.Core/Dashboard/DashboardFiles.cs`
- Test: `tests/AnbernicMcp.Tests/DevicePathTests.cs`, `tests/AnbernicMcp.DashboardTests/FilesTests.cs`

**Interfaces:**
- Produces:
  - `void DevicePath.EnsureRemovable()`: throws `Refused` ("Refusing to remove {path}: ...") unless `IsCard`, `Relative` is not empty and no segment starts with a dot.
  - `bool DevicePath.IsMainFolder`: on a card, one segment, or two whose first is `MUOS` ignoring case.
  - `Task DashboardClient.RemoveFileAsync(DevicePath file, CancellationToken ct)`: `DELETE api/files/{root}/remove/{path}`. `Refused` off a card or for the card itself; a 404 counts as done. Does not refuse dot segments.
  - `Task<bool> DashboardClient.RemoveEmptyFolderAsync(DevicePath folder, CancellationToken ct)`: `Refused` as above and for a main folder. Lists the folder first: `false` and untouched if it holds anything, `true` once it is gone or if it never was.

- [ ] **Step 1: Branch and commit the documents**

`git switch -c remove-files`, then commit the removal design and this plan by path.

- [ ] **Step 2: Write the failing tests**

```csharp
// DevicePathTests
[Theory]
[InlineData("system", "share/info/config/a.cfg")] [InlineData("boot", "x")] [InlineData("mmc", "")]
[InlineData("mmc", ".x")] [InlineData("mmc", "a/.b/c")]
public void EnsureRemovable_refuses(string root, string relative) =>
    Assert.Throws<AnbernicException>(() => DevicePath.Of(root, relative).EnsureRemovable());

[Theory]
[InlineData("ROMS", true)] [InlineData("muos", true)] [InlineData("MUOS/save", true)] [InlineData("Muos/Bios", true)]
[InlineData("ROMS/PS", false)] [InlineData("MUOS/save/file", false)]
public void IsMainFolder_is_the_top_of_a_card_and_inside_MUOS(string relative, bool main) =>
    Assert.Equal(main, DevicePath.Of("mmc", relative).IsMainFolder);
```

In `FilesTests`, create files with `dashboard.WriteFileAsync` (the client cannot upload dot names):

```csharp
[Fact] // the design's "check first"
public async Task A_file_in_a_hidden_folder_is_read_and_removed_on_its_own()
// ROMS/PS/Game/.hidden/Disc (1) #1.chd and .hidden/other.chd: DownloadAsync of the first gives its bytes;
// after RemoveFileAsync it is gone and other.chd is still there.

[Fact] public async Task Only_an_empty_folder_is_removed()
// with a file inside: false, file still there; after RemoveFileAsync: true, BrowseAsync null; again: true

[Theory] [InlineData("ROMS")] [InlineData("MUOS/save")]
public async Task A_main_folder_is_never_removed(string relative)   // ErrorKind.Refused, folder still there

[Fact] public async Task Removing_without_unlock_is_NeedsUnlock()   // fresh client; file still there
```

- [ ] **Step 3: Run both test projects** with `--filter-class "*DevicePathTests"` and `"*FilesTests"`. Expected: FAIL to compile.
- [ ] **Step 4: Implement** the four members. Correct the comment on `RemoveStagingAsync`, which says it is the only removal.
- [ ] **Step 5: Run them again.** Expected: PASS. If `A_file_in_a_hidden_folder_is_read_and_removed_on_its_own` fails because the dashboard refuses, stop and tell your human partner: the design's fallback (delete such a folder whole) changes Task 4.
- [ ] **Step 6: Commit** "Add removal rules and dashboard calls".

---

### Task 2: Copies on the PC

**Files:**
- Modify: `src/AnbernicMcp.Core/Changes/BackupStore.cs`, `src/AnbernicMcp.Core/Dashboard/DashboardFiles.cs`
- Test: `tests/AnbernicMcp.Tests/BackupStoreTests.cs` (new)

**Interfaces:**
- Produces:
  - `BackupStore(string backupDir, DashboardClient client, TimeProvider time, Func<long?>? freeBytes = null)`
  - `string NewRemovedFolder()`: a new `removed\yyyyMMdd-HHmmss[-n]`, named as `NewReplacedFolder` names its own.
  - `static IReadOnlyList<string> PathsIn(string folder, IReadOnlyList<DevicePath> files)`: one target per file, in order. Ignoring case, no target equals another target or another's `<target>.partial`; a clash gets ` (2)`, ` (3)` before the extension.
  - `Task KeepAsAsync(DevicePath file, string target, CancellationToken ct, IProgress<long>? received = null)`; `KeepAsync` uses it.
  - `long? FreeBytes()`: room on the backup folder's drive; `null` when the PC cannot say (a network share).
  - `DashboardClient.DownloadAsync(DevicePath file, Stream destination, CancellationToken ct, IProgress<long>? received = null)`: reports the bytes received so far.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Names_that_clash_on_the_PC_get_their_own_copies()
{
    var paths = BackupStore.PathsIn(@"C:\k",
        [.. new[] { "d/a:b.srm", "d/a_b.srm", "d/A_B.srm", "d/x.partial", "d/x" }.Select(p => DevicePath.Of("usb", p))]);

    Assert.Equal(5, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    Assert.DoesNotContain(paths, p => paths.Contains(p + ".partial", StringComparer.OrdinalIgnoreCase));
    Assert.EndsWith(@"usb\d\a_b.srm", paths[0]);
    Assert.EndsWith(@"usb\d\a_b (2).srm", paths[1]);
}

[Fact] public void Each_removal_gets_its_own_folder()
// two calls of NewRemovedFolder differ, both exist, both directly under <dir>\removed
```

- [ ] **Step 2: Run `dotnet test --project tests/AnbernicMcp.Tests --filter-class "*BackupStoreTests"`.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run it again**, then the whole project. Expected: PASS.
- [ ] **Step 5: Commit** "Add removed-file copies to the backup store".

---

### Task 3: Planning a removal

**Files:**
- Create: `src/AnbernicMcp.Core/Removal/RemovalPlanner.cs`, `src/AnbernicMcp.Core/Changes/ByteSize.cs`
- Modify: `src/AnbernicMcp.Core/Games/InstallPlanner.cs` (move its private `Size` to `ByteSize.Format`)
- Test: `tests/AnbernicMcp.DashboardTests/RemovalTests.cs` (new, set up like `RestoreTests`)

**Interfaces:**
- Consumes: Task 1's path rules; `BackupStore.FreeBytes`.
- Produces:
  - `static string ByteSize.Format(long bytes)`
  - `sealed class RemovalPlanner(DashboardClient client, DeviceState state, BackupStore backups, PendingChanges changes)`
  - `Task<PlannedChange> PlanAsync(string card, IReadOnlyList<string> paths, bool keepCopy, CancellationToken ct)`

**Behaviour:**
- Trailing slashes are trimmed. No paths: `Invalid`.
- Each path is resolved one segment at a time against listings, ignoring case, to the names on the card. A link in a middle segment: `Refused`. A missing one: `NotFound`. A folder that `IsMainFolder`: `Refused`, saying to name what is inside.
- A named folder is walked completely, dot entries included. Links are listed, never followed. Files are de-duplicated by resolved path.
- The count in the summary includes links; the size does not. The named paths, resolved, follow the colon, joined with `, `.
- Details, in order: `folder {path} (removed once empty)` per named folder; `remove {path} ({size})`, or `remove {path} (a link; not copied)`, for the first 500; `and {n} more files ({size}) in {folder}` per folder for the rest; then `copies go under {backup dir}\removed` or `No copy is kept. This cannot be undone.`
- With a copy asked for and `FreeBytes()` below the total: `NoSpace`.
- The change's verify step selects again and compares files (path, link, bytes, date) and folders. Any difference, or a path now missing: `Refused` "... has changed since the removal was planned. Plan it again." Then `state.EnsureInMenusAsync`.
- The apply step is a stub that throws `NotImplementedException`; Task 4 replaces it.

- [ ] **Step 1: Write the failing tests.** Seed `ROMS/PS/Game/Game.m3u`, `ROMS/PS/Game/.hidden/Disc 1.chd` and `.hidden/Disc 2.chd`, 5 bytes each.

```csharp
[Fact] public async Task Lists_hidden_files_and_says_a_copy_is_kept()
{
    var change = await Plan("ROMS/PS/Game");

    Assert.Equal("Remove 3 files (15 B) from mmc, keeping a copy on this PC: ROMS/PS/Game", change.Summary);
    Assert.Contains(change.Details, line => line.StartsWith("remove mmc/ROMS/PS/Game/.hidden/Disc 1.chd"));
    Assert.NotNull(await OnCard("ROMS/PS/Game/Game.m3u"));
}

[Fact] public async Task No_copy_is_said_before_any_name()
// a file with a 250-character path, keepCopy false: StartsWith "Remove 1 file (5 B) from mmc, NO COPY KEPT: ",
// Length <= 200, and the last detail is "No copy is kept. This cannot be undone."

[Theory] [InlineData("ROMS")] [InlineData("roms")] [InlineData("muos")] [InlineData("MUOS/save")]
[InlineData("Muos/BIOS")] [InlineData("ROMS/PS/Game/.hidden")] [InlineData("")]
public async Task Is_refused(string path)          // ErrorKind.Refused; seed MUOS/save and MUOS/bios first

[Theory] [InlineData("system")] [InlineData("boot")]
public async Task Only_cards(string root)          // ErrorKind.Refused

[Fact] public async Task A_missing_path_stops_the_plan()      // ["ROMS/PS/Game", "ROMS/PS/Nope"] → NotFound
[Fact] public async Task A_folder_may_end_with_a_slash_and_nothing_counts_twice()
// ["roms/ps/game/", "ROMS/PS/Game", "ROMS/PS/Game/Game.m3u"] → summary starts "Remove 3 files (15 B)"
[Fact] public async Task Past_500_files_the_rest_are_totalled()
// ExecAsync makes 600 files of 2 bytes in ROMS/PS/Big: 500 lines start "remove ",
// and one is "and 100 more files (200 B) in mmc/ROMS/PS/Big"
[Fact] public async Task No_room_on_the_PC_stops_a_plan_that_copies()
// BackupStore with freeBytes: () => 1 → NoSpace; with keepCopy false it plans
```

- [ ] **Step 2: Run `dotnet test --project tests/AnbernicMcp.DashboardTests --filter-class "*RemovalTests"`.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run it again**, plus `--filter-class "*InstallPlanTests"` for the moved formatter. Expected: PASS.
- [ ] **Step 5: Commit** "Plan removals".

---

### Task 4: Carrying a removal out

**Files:**
- Modify: `src/AnbernicMcp.Core/Removal/RemovalPlanner.cs`, `src/AnbernicMcp.Core/Changes/DeviceWriter.cs` (make `Untouched`, `Meter` and `Forward` `internal`)
- Test: `tests/AnbernicMcp.DashboardTests/RemovalTests.cs`

**Interfaces:**
- Consumes: Tasks 1 to 3; `DeviceWriter.Untouched(Exception)`; `TransferProgress`.
- Produces: `apply_change` on a removal returns `Removed {n} files ({size}) from {card}.` followed by ` Copies are in {folder}.` or ` No copy was kept.`, and, if any, ` Left in place, because something new is in it: {folders}.`

**Behaviour, in order:**
1. With a copy: `NewRemovedFolder`, then `KeepAsAsync` every file (not links) to its `PathsIn` target, with progress during each file. A copy whose size is not the planned size fails. Then run the Task 3 verify again. Any failure here, the folder included, goes through `Untouched`.
2. `ct.ThrowIfCancellationRequested()`; from here use `CancellationToken.None`.
3. Remove files and links: `.m3u` and `.sh` first, then `.cue` and `.gdi`, then the rest.
4. `RemoveEmptyFolderAsync` for every folder, deepest first.
5. A dashboard error in 3 or 4: "The removal stopped part way through. {error} Removed: ... Not removed: ... Copies of all the files are in {folder}. Plan it again to finish." Each list names at most 20, then "and {n} more".

- [ ] **Step 1: Write the failing tests** (handlers from `TestHandlers.cs`; unlock a client that uses one)

```csharp
[Fact] public async Task Copies_everything_then_removes_it()
// all three gone, ROMS/PS/Game gone, ROMS/PS still there; .hidden/Disc 1.chd is under
// removed\*\mmc\ROMS\PS\Game\ with its bytes; last progress report has Done == Total == 15
[Fact] public async Task Without_a_copy_nothing_is_written_to_the_PC()     // no removed\ folder
[Fact] public async Task The_playlist_goes_first()                         // first DELETE ends "Game.m3u"
[Fact] public async Task A_file_added_after_the_plan_stops_the_removal()   // Refused; all still there
[Fact] public async Task A_file_written_while_copying_stops_the_removal()
// InterferingHandler adds it at the first download: "Nothing on the handheld was changed", all still there
[Fact] public async Task A_file_written_while_deleting_is_left()
// added at the first DELETE: result has "Left in place", the new file is still there
[Fact] public async Task A_game_started_while_copying_stops_the_removal()
[Fact] public async Task A_dropped_connection_while_copying_removes_nothing()
[Fact] public async Task A_dropped_connection_while_deleting_is_reported_and_a_new_plan_finishes()
// drop the second DELETE: "stopped part way through", "Removed: mmc/ROMS/PS/Game/Game.m3u"; plan again, apply: gone
[Fact] public async Task Cancelling_while_copying_removes_nothing()
[Fact] public async Task A_backup_folder_that_cannot_be_written_removes_nothing()
// a file named "removed" in the backup folder: "Nothing on the handheld was changed", all still there
[Fact] public async Task A_link_is_removed_without_what_it_points_to()
// ln -s a file outside Game into it: after apply the link is gone, the target is still there and was not copied
```

- [ ] **Step 2: Run `--filter-class "*RemovalTests"`.** Expected: the new tests FAIL with `NotImplementedException`.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run it again**, plus `"*RestoreTests"` and `"*InstallApplyTests"`. Expected: PASS.
- [ ] **Step 5: Commit** "Carry out removals".

---

### Task 5: The tool, the documents and the handheld check

**Files:**
- Modify: `src/AnbernicMcp/Tools/FileTools.cs`, `src/AnbernicMcp/Tools/ChangeTools.cs`, `src/AnbernicMcp.Core/Registration.cs`, `README.md`, `docs/superpowers/specs/2026-12-28-anbernic-mcp-design.md`
- Test: `tests/AnbernicMcp.Tests/HostTests.cs`

**Interfaces:**
- Consumes: `RemovalPlanner.PlanAsync`.
- Produces: MCP tool `plan_remove(string root, string[] paths, bool keep_copy = true)`, `ReadOnly = true`, returning `ToolRunner.Planned`.

Tool description, exactly: "Prepares removing files or folders from a card and shows everything that would go. Nothing is removed until apply_change. A copy is kept on this PC unless keep_copy is false; pass false only when the person asks for that. A game can be several files: list its folder first and name them all. Saves stay unless you name them."

- [ ] **Step 1: Add `"plan_remove"`** to `Offers_exactly_the_tools_in_the_design`, between `plan_install` and `plan_restore`. Run `dotnet test --project tests/AnbernicMcp.Tests --filter-class "*HostTests"`. Expected: FAIL.
- [ ] **Step 2: Add the tool** to `FileTools` and register `RemovalPlanner`. In `apply_change`'s description, "the only tool that writes to the handheld" becomes "the only tool that changes the handheld". Run again. Expected: PASS.
- [ ] **Step 3: Update the documents.** README: replace "The server deletes nothing on the handheld except its own staging folder." with what is now true, add `plan_remove` to the tool table and `removed\<date-time>\` under Backups. Main design: the "No deleting" line points to the removal design; add the tool to the stage 1 table.
- [ ] **Step 4: Run `dotnet test`.** Expected: all PASS.
- [ ] **Step 5: Commit** "Offer plan_remove".
- [ ] **Step 6: Handheld check, with your human partner.** `dotnet publish src/AnbernicMcp -c Release -o publish` (close the sessions that are running the server first, or the file is locked). Then, in order:
  1. Check that the permission prompt for `apply_change` shows the summary line. **If it does not, stop: removal is not used on the real handheld.**
  2. Remove the dummy `Anbernic Test` two-disc install: the entry leaves the PS1 list and all its files are under `removed\`.

  Add the results to `docs/superpowers/notes/stage1-handheld.md`.
