# Anbernic MCP

An MCP server for a Windows or Linux PC that lets Claude work with an Anbernic handheld running MustardOS 2606.0
"Andromeda", over its Web Dashboard. Claude can look at the handheld, install, fix and remove games and back up saves.

Nothing on the handheld changes until you approve it: the `plan_` tools only show what would happen, and the one
tool that changes it, `apply_change`, asks you every time with a one-line summary. Replaced files are copied to the
PC first, and so are removed files unless you ask to skip that; the summary then says **NO COPY KEPT**.

## On the handheld

- Web Dashboard: **on**
- Authentication: **on** (changes and screenshots need the six-digit code)
- Remote View: **on** (for screenshots)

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

To set one, register with `-e`, here on Windows (on Linux, use the program path shown above):

```powershell
claude mcp add --scope user -e ANBERNIC_URL=192.168.1.5 anbernic -- "$PWD\publish\AnbernicMcp.exe"
```

## Using it

Ask in plain words, for example "back up my saves" or "install this game". For anything that changes the
handheld, Claude asks for the code under **Web Dashboard Code** and then shows the plan before applying it.

| Tool | Does |
|---|---|
| `device_status` | Battery, storage, what is running, where saves and BIOS files are |
| `unlock` | Trades the on-screen code for a session |
| `see_screen` | A screenshot |
| `list_files`, `read_file` | Look at folders, text files and logs (passwords are hidden) |
| `check_game` | System, BIOS and PortMaster information for a game |
| `plan_install`, `plan_edit`, `plan_restore` | Prepare a change and show it |
| `plan_remove` | Prepare removing files or folders from a card, and show every one |
| `backup_saves`, `list_backups` | Copy saves to the PC |
| `apply_change` | Carry out a planned change |

## Backups

Under `ANBERNIC_BACKUP_DIR`:

- `saves/<date_time>/` holds each save backup with a `manifest.json` of sizes, dates and hashes.
- `replaced/<date-time>/` holds every file that a change overwrote.
- `removed/<date-time>/` holds the copies made for a removal. A copy that did not finish is deleted. If a removal
  stops after copying and changes nothing, its copies stay and the message names the folder.

Nothing there is pruned. Ports that keep saves inside their own folder are not covered. Copies are named as Windows
can store them, on Linux too, so the folder can be moved from one to the other.

## Limits

- `boot` is never written; `system` only under `share/info/config/`.
- Removal works on the cards only. It never takes a whole card, a folder at the top of one (such as `ROMS`) or a
  folder directly inside `MUOS`. There is no undo: put things back from the copy.
- Edits, restores and removals are refused unless the handheld is in its menus. Installing is allowed while you play, also
  with `overwrite`; do not overwrite the game that is running.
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
