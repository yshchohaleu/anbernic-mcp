# Anbernic MCP

An MCP server for a Windows or Linux PC that lets Claude work with an Anbernic handheld running MustardOS 2606.0
"Andromeda", over its Web Dashboard and, on Windows, over a USB cable. Claude can look at the handheld, install, fix
and remove games and back up saves.

Nothing on the handheld changes until you approve it: the `plan_` tools only show what would happen, and the one
tool that changes it, `apply_change`, asks you every time with a one-line summary. Replaced files are copied to the
PC first, and so are removed files unless you ask to skip that; the summary then says **NO COPY KEPT**.

## On the handheld

- Web Dashboard: **on**
- Authentication: **on** (changes and screenshots need the six-digit code)
- Remote View: **on** (for screenshots)
- Optional, with a Windows PC: USB Function: **MTP** (to work over the cable, see Using it)

## Build and register

You need the .NET 10 SDK. In the repository folder, on either system:

```
dotnet publish src/AnbernicMcp -c Release -o publish
```

Then register the program it built, giving its full path. On Windows:

```powershell
claude mcp add --scope user anbernic -- "$PWD\publish\AnbernicMcp.exe"
```

On Linux:

```bash
claude mcp add --scope user anbernic -- "$PWD/publish/AnbernicMcp"
```

On Linux, the name `muos.local` is found through Avahi. If the handheld is not reached, install Avahi and its name
lookup (`avahi-daemon` and `libnss-mdns` on Debian and Ubuntu), or set `ANBERNIC_URL` to the handheld's IP address
(see Settings).

## Settings

Environment variables, all optional:

| Variable | Default | Use |
|---|---|---|
| `ANBERNIC_URL` | `http://muos.local` | The handheld's address, such as `192.168.1.5` |
| `ANBERNIC_BACKUP_DIR` | `%USERPROFILE%\AnbernicBackups` on Windows, `~/AnbernicBackups` on Linux | Where copies are kept on the PC |
| `ANBERNIC_USB` | on, on Windows | `off` uses Wi-Fi only, also with the cable in |
| `ANBERNIC_ANSWER_AFTER` | `45` | Seconds a call waits for a copy before it answers that the copy goes on (see Long copies) |

To set one, register with `-e`, here on Windows (on Linux, use the program path shown above):

```powershell
claude mcp add --scope user -e ANBERNIC_URL=192.168.1.5 anbernic -- "$PWD\publish\AnbernicMcp.exe"
```

## Using it

Ask in plain words, for example "back up my saves" or "install this game". For anything that changes the
handheld, Claude shows the plan before applying it. Over Wi-Fi it first asks for the code under
**Web Dashboard Code**.

| Tool | Does |
|---|---|
| `device_status` | Battery, storage, what is running, where saves and BIOS files are |
| `unlock` | Trades the on-screen code for a session |
| `see_screen` | A screenshot |
| `list_files`, `read_file` | Look at folders, and at text files and logs up to 100 KB |
| `copy_file` | Copy one file of any size and kind to the PC |
| `check_game` | System, BIOS and PortMaster information for a game |
| `plan_install`, `plan_edit`, `plan_restore` | Prepare a change and show it |
| `plan_remove` | Prepare removing files or folders from a card, and show every one |
| `plan_create_folder` | Prepare making an empty folder |
| `backup_saves`, `list_backups` | Copy saves to the PC |
| `apply_change` | Carry out a planned change |
| `check_copy`, `stop_copy` | See how a long copy is doing, or stop it |

### Long copies

The program that runs the server gives a call only so long (the Claude desktop app, 3 minutes), then cancels it and
restarts the server, and either would cut a copy off. So `apply_change`, `backup_saves` and `copy_file` answer after 45
seconds even when the copy is not finished. It goes on, and Claude asks `check_copy` until it has ended. Until then:

- Whatever else would go to the handheld is refused at once, except screenshots and `unlock`, which go over Wi-Fi.
- Keep the program open: quitting it stops the server, and the copy with it.
- To stop a copy, ask Claude to (`stop_copy`). Do not unplug the cable.

### Over the USB cable

With a Windows PC, the handheld on the cable and USB Function set to **MTP**, what is on SD1 and SD2 is read and
written over the cable. Neither Wi-Fi nor the code is needed for that. Linux always uses Wi-Fi.

Windows keeps the size and date a file had when it first saw it, so the handheld itself is asked about each file. That
takes about 2 seconds for every hundred files listed. With Wi-Fi on, folders of more than a hundred are quicker.

Wi-Fi is still needed for `system`, `boot` and `usb`, for screenshots, and for battery, versions and what is running.
Installing and checking a game need the handheld's list of systems, which only Wi-Fi gives: the last one is kept on
the PC, so turn Wi-Fi on once.

When Wi-Fi answers, it also checks what the cable is about to do. When it does not, this is not checked, and the plan
or its result says so:

- **That no game is running.** Close it before you edit, restore or remove: an open game can save over a restored
  save, or be using files that are being removed.
- That the handheld on the cable is the one you mean: its maker's name is all there is to go on.
- That nothing is left of an earlier copy that was stopped part way: the cable does not show half-copied files.

Do not unplug the cable during a copy: in a trial, pulling it crashed the handheld. Set Idle Sleep to off on the
handheld before a large copy (not tested whether it is needed).

A file being replaced is first renamed to `.anbernic-….old` beside it, and deleted once the new one has its name. If a
change stops between the two, both are on the card and the message names them: give the one you want the old name, in
File Explorer. If the handheld stops answering, the server says the cable is still busy until it does; if it never does,
unplug the cable and plug it in again.

## Backups

Under `ANBERNIC_BACKUP_DIR`:

- `saves/<date_time>/` holds each save backup with a `manifest.json` of sizes, dates and hashes.
- `replaced/<date-time>/` holds every file that a change overwrote.
- `removed/<date-time>/` holds the copies made for a removal. A copy that did not finish is deleted. If a removal
  stops after copying and changes nothing, its copies stay and the message names the folder.

- `copied/<date-time>/` holds each file copied with `copy_file` when no other folder was named.

Nothing there is pruned. Ports that keep saves inside their own folder are not covered. Copies are named as Windows
can store them, on Linux too, so the folder can be moved from one to the other.

## Limits

- `boot` is never written; `system` only under `share/info/config/`.
- Removal works on the cards only. It never takes a whole card, a folder at the top of one (such as `ROMS`) or a
  folder directly inside `MUOS`. There is no undo: put things back from the copy.
- Edits, restores and removals are refused unless the handheld is in its menus. Over the cable with Wi-Fi off, this
  cannot be checked. Installing is allowed while you play, also with `overwrite`; do not overwrite the game that is
  running.
- A file already on the handheld with the same size is taken to be installed. Ask for `overwrite` to have the
  contents compared, for example after patching a ROM.
- `check_game` uses PortMaster's list on the card. Without one it fetches the current list from GitHub, which is
  the only request that leaves your network.

## Tests

Docker must be running (Docker Desktop on Windows, Docker Engine on Linux): one test project runs the real
MustardOS dashboard server in a container, built
from the [MustardOS/frontend](https://github.com/MustardOS/frontend) source (GPL-3.0) when the image is made.

```powershell
dotnet test
```
