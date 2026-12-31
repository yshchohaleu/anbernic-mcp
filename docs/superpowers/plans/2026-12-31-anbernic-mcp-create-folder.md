# Creating Folders Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A `plan_create_folder` tool that, once approved, makes an empty folder on the handheld.

**Architecture:** A `FolderPlanner` plans the change like `EditPlanner` does, and `apply_change` carries it out through
a new `IChangeWriter.CreateFolderAsync`: the dashboard's `mkdir` over Wi-Fi, the existing folder creation over the
cable.

**Tech Stack:** .NET 10, ModelContextProtocol C# SDK, xUnit v3, Testcontainers with the real dashboard.

**Spec:** [the design](../specs/2026-12-31-anbernic-mcp-create-folder-design.md)

## Global Constraints

- `apply_change` is the only thing that changes the handheld; `plan_create_folder` is `ReadOnly = true`.
- Writable places are those of `DevicePath.EnsureWritable`.
- Approval line: `Create folder mmc/ROMS/PS/Homebrew`.
- "Created" is never said of a folder that is not there, or was there already.

## Review Focus

- `roms/ps/New` when the card has `ROMS/PS`: made inside them, no second folder.
- A name a card cannot hold (`Best: of`, `Games.`, `Games `): refused before anything is made.
- A trailing slash (`ROMS/PS/Homebrew/`): the same as without.
- SD2 not inserted: says the storage is not there, instead of planning folders on it.
- A cable call with no answer: says it is not known whether the folder was made, not that nothing changed.

---

### Task 1: Making a folder, over both ways

**Files:**
- Modify: `src/AnbernicMcp.Core/Changes/IChangeWriter.cs`, `DeviceWriter.cs`, `UsbWriter.cs`,
  `src/AnbernicMcp.Core/Dashboard/DashboardFiles.cs`
- Modify: `tests/AnbernicMcp.DashboardTests/ContainerUsb.cs` (`CreateFolderAsync` returns early when
  `Ignores("create", folder)`)
- Test: `tests/AnbernicMcp.DashboardTests/CreateFolderWriterTests.cs`

**Interfaces:**
- Produces: `Task IChangeWriter.CreateFolderAsync(DevicePath folder, CancellationToken ct)`;
  `Task DashboardClient.CreateFolderAsync(DevicePath folder, CancellationToken ct)`

- [ ] **Step 1: Write the failing tests**
  - `Over_wifi_makes_the_folder_and_those_above_it`: `mmc/ROMS/Arcade/Home Brew é` is a directory afterwards.
  - `Over_wifi_makes_one_in_the_config_folder`: `system/share/info/config/My Core`.
  - `Over_wifi_a_folder_already_there_is_not_reported_made`: `ErrorKind.Refused`,
    message `mmc/ROMS is already on the handheld.`
  - `Over_the_cable_makes_the_folder_and_those_above_it`: nested path is a directory; `_usb.Log` is the two
    `create` lines.
  - `A_folder_the_handheld_does_not_make_is_not_reported_made`: `_usb.Ignores` for `create`; message starts
    `Nothing on the handheld was changed. The handheld did not create mmc/`.
  - `A_failure_part_way_removes_what_was_made`: the second `create` throws; neither folder is left.
  - `A_create_with_no_answer_does_not_claim_nothing_changed`: `Before` throws with `CableUnanswered = true`;
    message contains `It is not known whether mmc/ROMS/New was created.`
  - `The_cable_refuses_what_it_does_not_reach`: `usb/games` and `system/share/info/config/a` give
    `ErrorKind.Refused`; `_usb.Log` is empty.
- [ ] **Step 2: Run them; expect a build error, `CreateFolderAsync` is not defined**

  Run: `dotnet test tests/AnbernicMcp.DashboardTests --filter-class "*CreateFolderWriterTests"`
- [ ] **Step 3: Implement**
  - `DashboardClient.CreateFolderAsync`: `EnsureWritable`, `POST` to `Url("mkdir", folder)` with an empty body and
    `AddSystemHeader`, limited by `MoveTimeout`; a 409 becomes `ErrorKind.Refused`,
    `{folder} is already on the handheld.`
  - `DeviceWriter.CreateFolderAsync`: call it, then `_dashboard.FindAsync` must give a directory, else
    `ErrorKind.Unavailable`, `The handheld did not create {folder}.`
  - `UsbWriter.CreateFolderAsync`: `EnsureReachable`, `MakeAsync`, then `ListedAsync` must give a directory, else the
    same message. On failure `TryUndoAsync([], made)` and `DeviceWriter.Untouched`; when `CableUnanswered`, throw
    `{e.Message} It is not known whether {folder} was created.` instead.
- [ ] **Step 4: Run the same command; expect all to pass**
- [ ] **Step 5: Commit** `Make folders over Wi-Fi and the cable`

---

### Task 2: Planning it, the tool, and the documents

**Files:**
- Create: `src/AnbernicMcp.Core/Files/FolderPlanner.cs`, `src/AnbernicMcp.Core/Device/CardName.cs`
- Modify: `src/AnbernicMcp.Core/Games/InstallPlanner.cs` (its `CheckName` moves to `CardName.Check`, message
  unchanged), `src/AnbernicMcp.Core/Registration.cs`, `src/AnbernicMcp/Tools/FileTools.cs`
- Modify: `README.md`, `docs/superpowers/specs/2026-12-28-anbernic-mcp-design.md` (tool table, dashboard calls)
- Test: `tests/AnbernicMcp.DashboardTests/CreateFolderTests.cs`, `tests/AnbernicMcp.Tests/HostTests.cs`

**Interfaces:**
- Consumes: `IChangeWriter.CreateFolderAsync`
- Produces: `FolderPlanner(ICardReaders, Menus, PendingChanges).PlanAsync(string root, string path,
  CancellationToken)` returning `Task<PlannedChange>`; `CardName.Check(string name, string what)`;
  tool `plan_create_folder(root, path)`

- [ ] **Step 1: Write the failing tests**
  - `Plans_and_makes_the_missing_folders`: summary `Create folder mmc/ROMS/PS/Homebrew`; details
    `create folder mmc/ROMS/PS` and `create folder mmc/ROMS/PS/Homebrew`; nothing on the card until applied; result
    starts `Created mmc/ROMS/PS/Homebrew.`
  - `Keeps_the_spelling_the_card_has`: asked `roms/ps/New` → summary `Create folder mmc/ROMS/PS/New`.
  - `A_trailing_slash_is_the_same_folder`.
  - `Says_when_plan_remove_will_not_take_it_away`: `mmc/Mine` has the detail
    `plan_remove will not remove mmc/Mine: it would have to be deleted by hand`; `ROMS/PS/x` has no such line.
  - `Refuses`, as a theory: folder already there (`mmc/ROMS is already there.`), in another case too; a file in the
    way (`mmc/ROMS/a.chd is a file.`); `boot`; `ROMS/.hidden`; `ROMS/Best: of`; `ROMS/Games.`; `ROMS/Games `.
  - `A_card_that_is_not_in_is_said`: root `usb`, not mounted in the container → `ErrorKind.NotFound`,
    `The storage usb is not available on the handheld.` (If the container has `/mnt/usb`, use an unmounted `sdcard`
    through the cable stand-in with `SecondCard = false`.)
  - `A_folder_that_appears_before_apply_stops_it`, `A_running_game_stops_it`.
  - `A_locked_handheld_asks_for_the_code`: locked client → `ErrorKind.NeedsUnlock`, folder not made.
  - `Over_the_cable_it_needs_no_code`: `CableRoute`, result ends `Done over the USB cable.`
  - `HostTests.Offers_exactly_the_tools_in_the_design` lists `plan_create_folder` before `plan_edit`.
- [ ] **Step 2: Run; expect failure (`FolderPlanner` not defined, tool missing)**

  Run: `dotnet test tests/AnbernicMcp.DashboardTests --filter-class "*CreateFolderTests"`
- [ ] **Step 3: Implement**
  - `PlanAsync`: trim trailing `/`, `EnsureWritable`, require the root to be there, walk one name at a time with
    `reader.FindAsync`, `CardName.Check` each missing name on a card. Footprint: the missing folders.
  - `verify`: walk again, require the same missing folders, else `ErrorKind.Refused`, `... has changed since the
    folder was planned. Plan it again.`; then `menus.EnsureAsync`.
  - `apply`: `context.Writer.CreateFolderAsync(target)`, return `Created {target}.`
  - Tool description says it is not needed before `plan_install` or `plan_edit`, which make their own folders.
- [ ] **Step 4: Run the whole suite; expect all to pass**

  Run: `dotnet test AnbernicMcp.slnx`
- [ ] **Step 5: Commit** `Add plan_create_folder`
