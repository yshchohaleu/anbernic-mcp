# Anbernic MCP: design

Date: 2026-12-28. Status: approved 2026-12-28. Stage 1 is built; stage 2 is not.

This replaces the first written plan. Dashboard facts were checked against the source at tag `2606.0_Andromeda` (`MustardOS/frontend` `module/muweb.c`, `module/muscreen.c`, `input/common/remote.c`; `MustardOS/internal` `script/`). Port rules come from the PortMaster wiki pages on [packaging](https://portmaster.games/contribute/porting/packaging/) and [build environments](https://portmaster.games/contribute/porting/build-environments/).

Changed 2026-12-30, for stage 2: what [the port trial](../notes/port-trial.md) showed on the handheld, and what [the USB design](2026-12-29-anbernic-mcp-usb-design.md) and [the Linux design](2026-12-29-anbernic-mcp-linux-design.md) added after this was written.

## Why

Yury plays on an Anbernic RG40XX H running MustardOS 2606.0 "Andromeda". Most of his time with Claude on it goes to setup: finding the right menu, putting files in the right folder, multi-disc games, missing BIOS files, and "will this run?". The server lets Claude see and change the handheld directly, so setup gets shorter and playing gets longer. The same base also supports making his own ports, both engine-based and native.

## Stages

One design, built in two stages, each with its own implementation plan.

| Stage | Covers | Starts with |
|---|---|---|
| 1. Setup tools | Goals 1 to 5 | The plan written first |
| 2. Port tools | Goal 6 | A short trial on the handheld of what the source cannot prove |

## Goals

1. **See the screen:** Claude gets a current screenshot, so its instructions match the menu Yury is on.
2. **Install a game properly:** right folder, `.m3u` for multi-disc games, BIOS check, no manual copying.
3. **"Will it run?":** facts about the device, its supported systems and PortMaster's catalogue.
4. **Fix a game:** read logs and settings, propose an edit, keep the old version.
5. **Back up saves:** dated copies on the PC, with restore.
6. **Make a port:** start from a similar one, build it if it is native C or C++, check it, push it, test-run it, and check it against PortMaster's rules. Covers engine-based games (LÖVE, Godot, GameMaker) and native ones.

## Non-goals

- Finding or downloading games or BIOS files. The server only copies files Yury already has.
- Extracting or converting game files.
- RetroArch memory or save-state control. `mcp-retroarch` covers RetroArch; it does not reach games running in Pickles.
- Pressing buttons outside a port test Yury approved. Quitting games through the dashboard.
- SSH, or anything that needs a root login.
- Working away from the home network.
- Submitting a port for him (no fork, no pull request).
- 32-bit builds.

## Anti-goals

- Claude changing the handheld without Yury seeing the change first. The one exception is a button window (stage 2), where one approval covers every press.
- A half-copied game or a lost save after Wi-Fi drops.
- Confident answers from stale facts. The device's own data wins over anything hard-coded.

## Constraints

- A C# console program on the Windows PC. MCP over stdio to Claude, HTTP to the dashboard at `http://muos.local` (port 80). No SSH, no root login.
- The dashboard closes the connection after each request, takes one upload at a time, needs `Content-Length` on uploads, and refuses to write any path with a segment starting with a dot.
- Screenshots need both Authentication and Remote View on (both are the default). With Remote View privacy on (the default), the device withholds them while its code, password, network-profile, proxy or web-services screen is open.
- The unlock code has six digits and changes every 30 seconds. Five wrong codes in a minute cause a lockout that grows to 15 minutes. A session ends after 30 minutes unused, or when the dashboard restarts.
- **Pickles**, MustardOS's own emulator, is the default in 2606.0 for libretro systems. Its saves and settings live in `MUOS/pickles/`, not with RetroArch's.
- Port tools need a client that can edit files on the PC, such as Claude Code. Native builds need Docker Desktop.
- Test runs need Remote Controls on (off by default) and Remote View set to Live.
- The RG40XX H is 64-bit ARM. A program built on Ubuntu 22.04 needs glibc 2.35 or newer on the device.
- Files the dashboard creates have no run permission of their own. exFAT and FAT32 cards grant it anyway; ext4 cards don't, so ports need an exFAT or FAT32 card.

## Approaches

### Reaching the handheld

| Approach | Trade-off | Decision |
|---|---|---|
| Web dashboard HTTP API | On by default, no root login, rotating unlock code. No call to launch games. | **Chosen** |
| SSH and SFTP | Can do everything. Needs a root login with a well-known default password. | Not used |
| Server on the handheld | No PC needed. Battery drain, 1 GB RAM, breaks on firmware updates. | Rejected |

### Starting a port test run

| Approach | Trade-off | Decision |
|---|---|---|
| Claude presses buttons through the dashboard | Hands-off. Finds its way by screenshot, and presses are not approved one by one. | **Chosen** |
| Yury presses launch, Claude watches | Every change stays in his hands. He has to be at the handheld for every run. | Rejected |
| SSH | Direct launch and stop. Needs the root login. | Not now; revisit if button launching proves unreliable |

### Compiling native ports

| Approach | Trade-off | Decision |
|---|---|---|
| Emulated 64-bit ARM Ubuntu 22.04 container | What PortMaster builds on, and libraries install as usual. Slow. | **Chosen** |
| Cross-compiler in an ordinary PC container | Fast. Libraries for the other processor are fiddly to install. | If builds prove too slow |
| PortMaster's prebuilt builder image | Ready-made, not inspected. | Not now |

### Proving it works before it touches the card

| Approach | Trade-off | Decision |
|---|---|---|
| Real 2606.0 dashboard in a Docker container with a pretend card | Same code as the handheld. One-off setup, needs Docker. | **Chosen** |
| Stand-in dashboard written in C# | Fast, no Docker. Repeats any misreading of the source. | Rejected |
| Straight to the handheld, read-only tools first | Least setup. Handheld must be awake, and write tools get developed against real saves. | Rejected |

## How it works

```
Claude --MCP/stdio--> AnbernicMcp --HTTP--> dashboard on the handheld
                          |
                          +--> PC folders: save backups, replaced files, port projects
                          +--> Docker: native port builds
```

**Reading is free, writing is two steps.** A `plan_` tool describes a change and returns a change ID, a one-line summary and the details (file list or diff). Only `apply_change` writes to the handheld. The one other tool that acts on it is `press_buttons`, which works only inside a window that `apply_change` opened.

### The approval step

- `apply_change(change_id, summary)` refuses unless `summary` is exactly the server's line for that change. So the line shown in the permission prompt is guaranteed to describe what will happen.
- The tool carries `_meta["anthropic/requiresUserInteraction"] = true`. Claude Code then asks every time, in auto and bypass modes too, and offers no "don't ask again". Other MCP clients may ignore the mark.
- Summaries are one line, at most 200 characters:
  - `Install Final Fantasy VII: 4 files (1.3 GB) to sdcard/ROMS/PS, replaces nothing`
  - `Edit mmc/MUOS/pickles/settings/example.ini: 2 replacements`
  - `Restore saves from 2026-12-20 14:30: replaces 3 files, adds 1`
  - `Push port mygame to mmc: 3 changed files (2.1 MB)`
  - `Let Claude press buttons on the handheld for 10 minutes`

## Stage 1: setup tools

| Tool | Changes the handheld? | Needs unlock? | Does |
|---|---|---|---|
| `device_status` | No | No | Battery, storage, what is running, temperature, memory, versions, which card holds saves and BIOS. Warns if Authentication is off. |
| `unlock(code)` | No | | Exchanges the on-screen code for a session |
| `see_screen` | No | Yes | Requests a new screenshot and returns it |
| `list_files(root, path)` | No | No | Folder listing with sizes, dates and free space |
| `read_file(root, path, tail_lines?)` | No | No | Text files and log tails, at most 100 KB |
| `copy_file(root, path, folder?)` | No (writes to the PC) | No | Copies one file of any size and kind to a named or dated folder, never over a file that is there |
| `check_game(title, system?)` | No | No | Device facts, matching system and BIOS status, matching ports |
| `plan_install(system, title, files, card?, folder?, overwrite?, bios_files?)` | No | No | Builds the copy list and playlist, reports BIOS |
| `plan_edit(root, path, replacements)` | No | No | Shows a diff for a text file |
| `backup_saves` | No (writes to the PC) | No | Copies saves to a dated folder |
| `list_backups` | No | No | Lists backups |
| `plan_restore(backup, only?)` | No | No | Prepares a restore |
| `plan_remove(root, paths, keep_copy?)` | No | No | Prepares removing files or folders, see [the removal design](2026-12-28-anbernic-mcp-removal-design.md) |
| `plan_create_folder(root, path)` | No | No | Prepares making an empty folder, see [the folder design](2026-12-31-anbernic-mcp-create-folder-design.md) |
| `apply_change(change_id, summary)` | **Yes** | Yes | Carries out one planned change |
| `check_copy(id)` | No | No | How a copy that outlasted its call is doing, or how it ended |
| `stop_copy(id)` | No | No | Stops such a copy, unless its files are already being put in place |

`apply_change`, `backup_saves` and `copy_file` answer after `ANBERNIC_ANSWER_AFTER` seconds (45) even when the copy is not finished, and it goes on in the server. Programs give a call only so long (the Claude desktop app, 3 minutes), then cancel it and restart the server, and either would cut a copy off. Until the copy ends, the server refuses whatever would go to the handheld, except screenshots and `unlock`, which go over Wi-Fi.

Roots are the dashboard's: `mmc` (SD1), `sdcard` (SD2), `usb`, `system` (`/opt/muos`), `boot`.

### Installing a game

- **Card:** the one where that system's folder already has the most files. If neither has it, SD2 when present, otherwise SD1. `card` overrides.
- **Folder:** the existing folder the device maps to that system, using `MUOS/info/manifest/assign.json` from the card the device uses for it (folder name lower-cased, with spaces, `-`, `_` and `+` removed). If there is none, the plan stops and lists the accepted names, and Claude picks one.
- **Files:** given in disc order. A `.cue` or `.gdi` pulls in the track files it names, and a missing one stops the plan. With two or more discs, `<title>.m3u` lists them next to each other in the system folder, so the device shows one entry. A single disc gets no playlist.
- **BIOS:** each file the device's `core.json` lists for the system is reported as correct, wrong hash, missing or present with no known hash. The server downloads BIOS files to hash them. A missing BIOS never blocks: the lists often hold regional alternatives, and many default cores need none. BIOS files Yury has on the PC can be added to the plan. Each is matched to a listed name by hash, otherwise by file name, and goes to `MUOS/bios/` under that name.
- **Checks:** free space, and files already there. Same size means already installed and skipped. A different size is refused unless `overwrite`.

### Writing safely

These rules cover stage 2 pushes too.

- **Installs, restores and pushes are staged.** Files upload into `<card>/MUOS/anbernic-staging/<change_id>/` and move into place only once all have arrived: data files first, then `.cue`/`.gdi`, and the playlist or launch script last. A dropped connection during upload leaves the game list and saves untouched. Leftovers are removed by the next apply on that card.
- **Edits** are a single upload, which the dashboard already makes atomic.
- **Nothing is lost:** every file about to be replaced is first copied to `<backup dir>/replaced/<time>/` on the PC.
- **Re-check before writing:** the change is less than 15 minutes old and unused, the session is still unlocked, and the files on both sides are unchanged since the plan. A change is used up once writing starts; after a failure the report says what happened, and a new plan skips what already arrived.
- **Not under a running game:** edits, restores and pushes need a status reading taken after the call that shows the handheld in its menus with nothing running (`running.process` is `muxfrontend` and `running.content` is null). This adds up to about six seconds. Installs are allowed while playing.
- **Protected:** `boot` is never written. `system` is written only under `share/info/config/`, where the RetroArch settings live. Writes to a path with `..` or a segment starting with a dot are refused.
- **Deleting:** only as [the removal design](2026-12-28-anbernic-mcp-removal-design.md) allows. Otherwise the only thing the server removes from the handheld is its own staging folder.
- **Long copies** report progress, so Claude Code does not time them out.

### Editing files

Edits are exact text replacements, not whole new files. A replacement with empty "find" text on a file that does not exist creates it, for per-game override files. Values of keys containing `password`, `token` or `secret` are masked in diffs, not in `read_file`, and a replacement cannot touch a masked value.

### Saves

- **Backup:** `MUOS/save`, `MUOS/pickles/sram` and `MUOS/pickles/state`, from whichever card the device uses for each (SD2 if it has that `MUOS` folder, otherwise SD1). Written to a `.partial` folder and renamed when complete, with a manifest of paths, sizes, dates and SHA-256. Warns if a game is running.
- **Restore:** writes only files that differ and never deletes. `only` limits it to paths under one prefix.
- **Limits:** ports that save inside their own folder are not covered. Old backups are never pruned.

### Port catalogue

`check_game` reads PortMaster's cached list on SD1 (`MUOS/PortMaster/config/`) and the installed scripts in `ROMS/Ports`. If the card has no cache, the server fetches PortMaster's current `ports.json` from GitHub. That is the only request leaving the home network, and it carries nothing about Yury. The answer says which source was used and how old it is.

## Stage 2: port tools

### A port project on the PC

```
AnbernicPorts\mygame\
  package\          the layout PortMaster expects
    My Game.sh
    mygame\         game files, licenses\, libs.aarch64\
    port.json  README.md  screenshot.png  gameinfo.xml  cover.png (optional)
  source\           native ports only: code, build.sh, optional Dockerfile
```

Claude edits these with its normal file tools, including button mapping (`.gptk` files).

### Tools

| Tool | Acts on the handheld? | Needs unlock? | Does |
|---|---|---|---|
| `new_port(name, from)` | No (reads) | No | Starts a project from a port on the card or a folder on the PC |
| `build_port(name)` | No | No | Compiles a native port and inspects the result |
| `check_port(name, for_submission?)` | No (reads) | No | Checks the project |
| `plan_push_port(name, card?)` | No (reads) | No | Lists the files to send |
| `plan_button_control(minutes?)` | No | No | Prepares a button window |
| `press_buttons(steps)` | **Yes**, inside a window | Yes | Presses buttons or combinations, returns a screenshot |
| `port_status(name)` | No | For the screenshot | Running or not, load, memory, temperature, end of the log, screenshot |

With the handheld on the USB cable, `new_port`, `check_port`, `plan_push_port` and applying a push work without Wi-Fi or a code. Button control, the screen and what is running need Wi-Fi, and opening a button window needs the code even with the cable in.

### Starting from a similar port

`new_port` copies a port that is on the card, or a folder on the PC, into a new project under the new name. `conf/` and `log.txt` are left behind. To start from a PortMaster port, install it on the handheld with PortMaster first. `check_port` lists anything that still carries the old name.

### Building native ports

- `build_port` runs `source\build.sh` in the container. The build sees only the project folder and has no network, so what it needs goes in the `Dockerfile`.
- The result goes into `package\<name>\`.
- It reports the processor the program was built for, the newest glibc it needs, and libraries it needs that are not shipped with it.
- To also run on older firmware, change the base to Ubuntu 20.04.

### Checking

Every check:

- The launch script exists, is bash, and has Unix line endings (Windows editors add others, which break it).
- `GAMEDIR` points at the port's folder, and output goes to `log.txt`.
- The button map the script names exists and uses known button names.
- No symbolic links: exFAT cannot hold them.
- No two names that differ only in letter case, and none the card cannot hold.
- A program the script starts as `./name` is in the port's folder. Without it the launch fails without a word.
- Native: the program is 64-bit ARM, its glibc need matches `min_glibc`, and missing libraries are listed.
- Engine-based: whether the runtime named in `port.json` is on the handheld.

With `for_submission`, also PortMaster's rules: the required files, a screenshot of exactly 640x480, the naming rules, `port.json` fields, a `licenses` folder, and a name not already in PortMaster's catalogue. It ends with a reminder that PortMaster accepts a port only after documented testing on several firmwares.

### Pushing

- `plan_push_port` lists files that are new, changed since the last push, or a different size on the handheld.
- The script goes to `ROMS/Ports`, the folder to `ports/<name>` on the same card: where the port already is, otherwise SD2 when present, otherwise SD1. The PortMaster listing files (`port.json`, `README.md` and so on) stay on the PC.
- The rules under "Writing safely" apply, with one difference: a replaced file is not copied back to the PC when it is exactly what the server last pushed. Only Wi-Fi can tell that: the cable can show an old size and date for a file the handheld has rewritten, so over the cable a copy is always kept.
- Files under `conf/` are sent only when missing, so settings and saves made on the handheld survive. `log.txt` is never sent.
- A script with Windows line endings is refused, and so are two names that differ only in letter case.

### Test runs

1. Push the changes.
2. `plan_button_control`, then `apply_change`. The window lasts 10 minutes by default, 15 at most.
3. Claude walks the menus with `press_buttons` and launches the port.
4. `port_status` shows whether it runs, what it logs and what it costs.
5. Claude quits it with select+start, which PortMaster ports are wired to.

Safeguards:

- No window, no presses. The window closes when its time is up or the unlock ends.
- A button pressed or a stick moved on the handheld ends the window. The handheld itself refuses presses only for 1.8 s after a button goes down, and while a stick moves (from source, not observed). So while a window is open the server asks twice a second whether the handheld is being used, and closes the window when it is, or when it could not be asked for 1.8 s. This needs Device Input Priority on (the default); with it off the server refuses button control.
- Before every press the server lets the screen settle and checks the live picture. When it is hidden (code, password, network profile, proxy, web services) it does not press, so Claude cannot change the dashboard's own security settings.
- That check depends on Remote View privacy. With privacy off the handheld shows private screens too, so the server refuses button control.
- It never locks the physical buttons, and never touches volume or brightness.

**What this leaves open:** inside a window, Claude can do anything else the menus allow, including deleting files, with no further prompt. Every press shows in the chat.

### Performance

`port_status` samples the handheld's load, memory and temperature. The dashboard has no frame rate; a game that prints its own can be read from `log.txt`. The log is read over Wi-Fi when it answers, because the cable can cut short a file that is still being written. muOS's play record says `error` for every 64-bit port, so a run is not judged by it.

## Unlocking

The code is sent once and never retried automatically, to avoid the lockout. The session token stays in the server's memory, is never returned to Claude and is never logged. With Authentication off on the device, no unlock is needed, and the device refuses screenshots.

## Errors

Each message says what to do next: handheld unreachable (asleep, Wi-Fi or dashboard off; address setting), unlock needed, Remote View off or not Live, Remote Controls off, screen withheld (leave that screen), button window closed, card missing, not enough space, another upload still running, Docker not running, build failed (with the end of its output).

## Settings

`ANBERNIC_URL` (default `http://muos.local`), `ANBERNIC_BACKUP_DIR` (default `%USERPROFILE%\AnbernicBackups`) and `ANBERNIC_PORTS_DIR` (default `%USERPROFILE%\AnbernicPorts`).

## Code shape

- `src/AnbernicMcp.Core`: dashboard client, `DevicePath`, `PendingChanges`, screenshots and the features. Stage 2 reuses them and adds port checks, the build runner and button control.
- `src/AnbernicMcp`: the MCP host and thin tool classes.
- `tests/AnbernicMcp.Tests`: pure logic, including port checks.
- `tests/AnbernicMcp.DashboardTests`: against the real dashboard in Docker, with a pretend card, a fake screenshot script, status files the tests write, and the unlock code from `muweb --show-code`. A fake input socket records button presses. Dropped connections are simulated in the HTTP client. The GPL-3.0 dashboard source is fetched from GitHub when the image is built, not copied into this repo.
- .NET 10 and the official `ModelContextProtocol` C# SDK.

## Dashboard calls used

| Call | For |
|---|---|
| `GET /api/auth` | Whether a code is required and the session still valid |
| `POST /api/session` with `X-muOS-Code` | Unlock. Later requests send `X-muOS-Session`. |
| `GET /api/files`, `.../{root}/browse/{path}` | Cards present, listings, free space |
| `GET .../{root}/download/{path}` (ranges work) | Read, back up, hash |
| `PUT .../{root}/upload/{path}` | Write. Creates folders. 409 if another upload is running, 507 if out of space. |
| `POST .../{root}/move/{path}`, `DELETE .../{root}/remove/{path}` | Leave staging, clean it up |
| `POST .../{root}/mkdir/{path}` | Make a folder and the ones above it. 409 if it is there. |
| `GET /state/status.json`, `/state/detail.json` | Status, refreshed every 5 seconds |
| `POST /api/screen`, `GET /api/screen`, `GET /api/screen/image` | New screenshot, at most one per 10 seconds |
| `GET /api/screen/live` | A current frame, or "hidden", when Remote View is Live |
| `GET /api/input`, `POST /api/input/{button}`, `POST /api/input/clear` | Button control ready or in use; press and release; let everything go |
| `GET /api/tools/core/core.json` | Systems, folder names, default cores, BIOS |

Writes to `system` also send `X-muOS-System-Write: confirm`.

## To confirm on the handheld

**Last task of stage 1**, with Yury:

- `muos.local` resolves from the PC.
- `status.json` reads as expected in the menus and in a game.
- A staged install appears as one entry, and the move is quick.
- Screenshots are the right way up, and withheld on the code screen.
- Saves are where the backup looks.
- The PortMaster cache has the expected name.
- The desktop app's permission prompt shows the summary line.

**First task of stage 2**, tried 2026-12-30 ([notes](../notes/port-trial.md)):

| Question | Answer |
|---|---|
| Do remote presses reach a running port, including select+start? | Yes. The first try to quit did nothing, cause unknown; later ones quit it. |
| Do the physical buttons block remote presses? | Only for 1.8 s after each press, from source. Not observed. |
| Can a port be found and launched from screenshots? | Open: not said whether the port was started from the page. |
| Do a script and a program built on Ubuntu 22.04 run from the card? | Yes, from an exFAT card, copied over the cable. |
| Where does PortMaster keep its runtimes? | `mmc/MUOS/PortMaster/libs/`. |

**Also open:** whether the live picture is served on the handheld. The browser used in the trial could not show it, and every press depends on it.

## What changed from the first plan

1. Pickles is the default emulator, so backup and fixing cover `MUOS/pickles/`.
2. The permission prompt alone was not enough: it could be skipped and showed only an ID.
3. Port development is stage 2 of this design, not a separate later plan.
4. It runs over the dashboard. The SSH planned for it is not used; ports are launched by pressing buttons.
5. Screenshots have conditions: Authentication on, Remote View on, no private screen open.
6. Multi-file writes are staged, so a game cannot appear half-installed.
7. BIOS lists are alternatives, so gaps are reported and never block.

## Choices made for you, please check

These have not been discussed.

Stage 1:

- Staging folder for installs and restores.
- Installs that overwrite also keep the old file on the PC.
- `apply_change` re-checks files on both sides.
- `plan_install` can copy BIOS files from the PC.
- Edits are replacements, with passwords and tokens masked in the diff.
- Edits and restores need the handheld to be in its menus, not merely out of a game.
- Restore never deletes, and backups are never pruned.
- Two projects, .NET 10.

Stage 2:

- One approval opens a button window of at most 15 minutes.
- Button control requires Remote View set to Live, so each press is checked against the current screen.
- Native builds use an emulated Ubuntu 22.04 container with no network, 64-bit only.
- `new_port` does not download from PortMaster, in line with "never downloads games".
- Pushes don't keep copies of files the server itself put there, where Wi-Fi can tell.
- The server watches the handheld's buttons while a window is open, and closes it on the first use (2026-12-30).

## Left to the builder

Class and method design, message wording, polling and retry timings, test data.
