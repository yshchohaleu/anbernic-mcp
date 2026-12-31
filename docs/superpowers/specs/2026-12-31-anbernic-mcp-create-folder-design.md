# Creating folders on the handheld: design

Date: 2026-12-31. Status: approved 2026-12-31. Built; not yet tried on the handheld.

Adds to [the main design](2026-12-28-anbernic-mcp-design.md).

## Why

The server makes folders only on the way to installing a game or writing a file. There is no way to make an empty one,
for example to fill by hand later.

## Goals

- Make an empty folder, with the folders missing above it.
- Shown first and approved, like every other change.

## Non-goals

- Several folders in one approval.
- Renaming or moving folders.
- Removing folders that `plan_remove` refuses to remove.

## Anti-goals

- A folder made without approval.
- "Created" reported when the folder is not there, or was there already.

## Approaches

| Approach | Trade-off | Decision |
|---|---|---|
| `plan_create_folder`, carried out by `apply_change` | Two steps, like the other changes. | **Chosen** |
| A tool that makes the folder at once | One step, but the only way to change the handheld without approval. | Not used |
| `plan_edit` with a path ending in `/` | No new tool, but an edit that edits nothing is hard to describe. | Not used |

## How it works

One new tool, `plan_create_folder(root, path)`. It only reads.

**Where.** The same places a file may be written: `mmc`, `sdcard`, `usb`, and `share/info/config/` on `system`. Never
`boot`, never a name starting with a dot.

**The plan** follows the path one folder at a time under the names the card has, so letter case cannot make a second
folder. It stops when the folder is already there, or a file is in the way. It lists every folder that will be made.
When one of them is at the top of a card or directly inside `MUOS`, it says that `plan_remove` will not remove it.

**The approval line:** `Create folder mmc/ROMS/PS/Homebrew`.

**Applying:** check that no game is running and that nothing has appeared at that path, make the folder, then look
that it is there.

- Over the cable (`mmc`, `sdcard`): each missing folder is made in turn, as installs already do. If one fails, the
  empty ones just made are removed.
- Over Wi-Fi: `POST api/files/{root}/mkdir/{path}`. The dashboard makes the parents, answers 409 when the folder
  exists, and needs the unlock code. `system` also needs `X-muOS-System-Write: confirm`.

## Also changes

- The tool tables in the README and the main design, and the main design's table of dashboard calls.

## Testing

Against the real dashboard in Docker, over Wi-Fi and over the stand-in cable: a nested folder, each refusal, a folder
that appears between plan and apply, a locked handheld, and the `system` config folder.

## Before real use

Not tried on the handheld. Folder creation over the cable passed there as part of an install; the Wi-Fi call has only
been read in the dashboard's source.
