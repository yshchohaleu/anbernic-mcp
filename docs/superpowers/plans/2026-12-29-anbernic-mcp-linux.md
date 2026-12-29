# Linux Support Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The server builds, runs and passes its tests on Linux as it does on Windows.

**Architecture:** One code base. The few places that depend on how the PC treats paths are changed; the handheld side
is untouched.

**Tech Stack:** .NET 10, xunit.v3, Testcontainers.

**Spec:** [docs/superpowers/specs/2026-12-29-anbernic-mcp-linux-design.md](../specs/2026-12-29-anbernic-mcp-linux-design.md)

## Global Constraints

- Windows behaves as before. macOS is not a target.
- Backup copies are named as Windows can store them, on both systems.
- No file is silently left out of an install.
- `TreatWarningsAsErrors` stays on: Unix-only calls need an `OperatingSystem` guard.
- A test that can only run on one system skips on the other with a reason.

## Review Focus

- The backup folder does not exist yet, as on a first removal: free space is still known (Task 2).
- A game file is a symbolic link, common in Linux libraries: the real file's size and contents are installed (Task 4).
- A track is also named in `files` under its own spelling: it is installed once, under the `.cue`'s spelling (Task 3).

## Running tests

Windows: `dotnet test`. Linux: in `mcr.microsoft.com/dotnet/sdk:10.0` as an ordinary user, on a copy of the
working tree, with the Docker socket mounted and `TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal`.

- [ ] **Baseline:** run all tests on Linux before changing code, and note what fails.

---

### Task 1: Backup copies have the same names everywhere

**Files:**
- Modify: `src/AnbernicMcp.Core/Changes/BackupStore.cs` (`PcName`)
- Test: `tests/AnbernicMcp.Tests/BackupStoreTests.cs`

- [ ] **Step 1: Write the failing test**, and build `Names_that_clash_on_the_PC_get_their_own_copies` on
  `Path.Combine` instead of `C:\k` and backslashes.

```csharp
[Theory]
[InlineData("a:b.srm", "a_b.srm")]
[InlineData("Who? \"x\" <y>|*.srm", "Who_ _x_ _y___.srm")]
[InlineData("CON.srm", "_CON.srm")]
[InlineData("dot.", "dot._")]
public void A_copy_gets_the_same_name_on_every_PC(string given, string expected) =>
    Assert.Equal(expected, BackupStore.PcName(given));
```

- [ ] **Step 2: Run on Linux.** Expected: FAIL for the first two rows.
- [ ] **Step 3: Implement.** Replace `Path.GetInvalidFileNameChars()` in `PcName` with the fixed set
  `" < > | : * ? \ /` and the characters below a space.
- [ ] **Step 4: Run on Linux.** Expected: PASS.
- [ ] **Step 5: Commit.**

### Task 2: Free space is measured where the copies go

**Files:**
- Modify: `src/AnbernicMcp.Core/Changes/BackupStore.cs` (`DriveFreeBytes`)
- Test: `tests/AnbernicMcp.Tests/BackupStoreTests.cs`

- [ ] **Step 1: Replace `Room_is_known_for_a_folder_on_a_drive_and_not_for_a_network_share`** with three tests:

```csharp
// Room_is_known_for_a_folder_on_this_PC
Assert.True(Store(_folder).FreeBytes() > 0);
Assert.True(Store(Path.Combine(_folder, "not", "yet")).FreeBytes() > 0);
Assert.Equal(7, Store(_folder, () => 7).FreeBytes());

// Room_is_not_known_for_a_network_share (Windows only)
Assert.Null(Store(@"\\server\share\backups").FreeBytes());

// Room_is_measured_where_the_copies_go (Linux only): /proc is a file system of its own with no room in it
Assert.Equal(0, Store("/proc/no-such-folder").FreeBytes());
```

- [ ] **Step 2: Run on Linux.** Expected: `Room_is_measured_where_the_copies_go` FAILS with the root's free space.
- [ ] **Step 3: Implement.** On Windows keep the drive root. Elsewhere give `DriveInfo` the full path of the
  folder, or of its nearest existing parent.
- [ ] **Step 4: Run on Linux.** Expected: PASS.
- [ ] **Step 5: Commit.**

### Task 3: Letter case in disc sets and installs

**Files:**
- Create: `src/AnbernicMcp.Core/PcPaths.cs`
- Modify: `src/AnbernicMcp.Core/Games/DiscSet.cs` (`TrackFiles`), `src/AnbernicMcp.Core/Games/InstallPlanner.cs`
  (`Sources` and the loop over it)
- Test: `tests/AnbernicMcp.Tests/DiscSetTests.cs`, `tests/AnbernicMcp.DashboardTests/InstallPlanTests.cs`

**Interfaces (produced):**
- `internal static class PcPaths { StringComparer Comparer }`: ignores case on Windows only.
- `public sealed record GameFile(string Path, string Name)`: where the file is on this PC, and what it is called on
  the card.
- `DiscSet.TrackFiles(string file)` returns `IReadOnlyList<GameFile>`; `Name` is the spelling in the `.cue`/`.gdi`.

- [ ] **Step 1: Write the failing tests.** Existing `TrackFiles` assertions compare `.Select(track => track.Path)`.

`DiscSetTests`:

| Test | Files beside the cue | Cue names | Expect |
|---|---|---|---|
| `A_track_is_found_whatever_its_letter_case` | `game (track 1).bin` | `GAME (Track 1).BIN` | one track, `Name` as the cue, `File.Exists(Path)` |
| `An_exact_name_wins` (Linux only) | `Track.bin`, `track.bin` | `track.bin` | `Path` ends `track.bin` |
| `Names_differing_only_in_case_are_refused` (Linux only) | `Track.bin`, `TRACK.bin` | `track.bin` | `ErrorKind.Invalid` |

`InstallPlanTests` (cue text `FILE "GAME.BIN" BINARY`, file on the PC `game.bin`):

- `A_track_goes_to_the_card_as_the_cue_spells_it`: plan `[game.bin, game.cue]`; exactly one `Details` line ends
  its path in `.bin` / `.BIN`, and it contains `/GAME.BIN`.
- `Files_that_differ_only_in_case_are_not_merged` (Linux only): plan `[Crash.chd, crash.chd]` fails with
  `ErrorKind.Invalid` and "same name".

- [ ] **Step 2: Run on Linux.** Expected: compile errors first; with the old return type the case tests FAIL.
- [ ] **Step 3: Implement.** `TrackFiles` takes the exact name, else the only file that matches ignoring case, else
  refuses (several) or reports it missing (none); it drops repeats by `Path` with `PcPaths.Comparer`. `Sources`
  returns `List<GameFile>`, de-duplicates with `PcPaths.Comparer`, and prefers the `.cue`'s spelling for a file that
  is also given directly. `CheckNamesDiffer` stays ignoring case: the card does.
- [ ] **Step 4: Run on Linux.** Expected: PASS.
- [ ] **Step 5: Commit.**

### Task 4: A linked game file is installed whole

**Files:**
- Modify: `src/AnbernicMcp.Core/Games/InstallPlanner.cs` (`CompareAsync`, `CheckSources`)
- Test: `tests/AnbernicMcp.DashboardTests/InstallApplyTests.cs`

- [ ] **Step 1: Write the failing test** `A_linked_game_is_installed_whole` (not on Windows, where making a link
  needs extra rights): `crash.chd` is a symbolic link to another folder's file holding `data`; the plan's summary
  contains `(4 B)`, and after applying, the file on the card holds `data`.
- [ ] **Step 2: Run on Linux.** Expected: FAIL, the size being that of the link.
- [ ] **Step 3: Implement** `private static FileInfo Real(string file)` in `InstallPlanner`, returning the link's
  final target or the file itself, and use it wherever a source's size or time is read.
- [ ] **Step 4: Run on Linux.** Expected: PASS.
- [ ] **Step 5: Commit.**

### Task 5: The tests that rest on Windows file locking

**Files:**
- Test: `tests/AnbernicMcp.DashboardTests/RemovalTests.cs` (`A_half_copy_that_cannot_be_deleted_is_named`), and
  whatever else the baseline showed failing

- [ ] **Step 1:** Windows keeps the open file as now. Elsewhere make the copy's folder read-only
  (`File.SetUnixFileMode`), restore it in `finally`, and skip when `Environment.IsPrivilegedProcess`.
- [ ] **Step 2: Run on Linux and Windows.** Expected: PASS.
- [ ] **Step 3: Commit.**

### Task 6: README

**Files:**
- Modify: `README.md`

- [ ] **Step 1:** Say Windows or Linux PC. Register commands for both. Default backup folder for both
  (`%USERPROFILE%\AnbernicBackups`, `~/AnbernicBackups`). For `muos.local` on Linux: Avahi with its name lookup
  (`libnss-mdns` on Debian and Ubuntu), or the handheld's address in `ANBERNIC_URL`. Tests need Docker.
- [ ] **Step 2:** On Linux, publish and send the published program an MCP `initialize` and `tools/list`. Expected:
  13 tools.
- [ ] **Step 3: Commit.**

### Finish

- [ ] All tests pass on Linux and on Windows.
- [ ] Review the branch's diff against the spec.
