# Running on Linux: design

Date: 2026-12-29. Status: approved 2026-12-29.

Adds to [the main design](2026-12-28-anbernic-mcp-design.md), which was written for a Windows PC.

## Why

So that the server can be used from a Linux PC as it is from a Windows one, including by someone who clones the
public repository.

## Goals

- Build, register and use the server on Linux, with the same tools behaving the same way.
- Keep Windows as it is.
- The full tests pass on both.

## Non-goals

- macOS.
- Ready-made downloads, or a Docker image of the server.

## Anti-goals

- A backup made on one system that cannot be restored on the other.
- A file silently left out of an install.

## Approaches

| Approach | Trade-off | Decision |
|---|---|---|
| Fix what differs in the one code base; build from source | Nothing new to maintain. Needs the .NET SDK. | **Chosen** |
| Also offer ready-made downloads | Easier to start, but a release process to keep up. Not needed to run it. | Not used |
| Run the server in Docker | No SDK, but it cannot see game files without extra setup. | Not used |

## What changes

- **Free space** for copies is measured where the copies go, not on the root file system.
- **Disc tracks.** A track that a `.cue` or `.gdi` names is found whatever the letter case of the file, and goes to
  the handheld under the name the `.cue` or `.gdi` uses, as on Windows. A file of exactly that name wins. Without
  one, several files that differ only in case are refused.
- **Files on the PC that differ only in case** are two files on Linux. An install that names both is refused, as any
  two files that would have one name on the card.
- **Linked files** (found while planning). A game, track or BIOS file that is a symbolic link is installed from the
  file it points to. Before, its size was read from the link, which cut the game off on the card.
- **Backup copies** get names that Windows can store, on both systems, so a backup folder can move between them.
- **Tests** that rely on how Windows treats paths and open files are made to hold on both.
- **README** gets the Linux steps to build and register, and says what `muos.local` needs: Avahi with its name
  lookup, or else the handheld's address in `ANBERNIC_URL`.

## Testing

All tests run on Windows, and in a .NET SDK container on Linux as an ordinary user. A real Linux PC with the
handheld is not part of this.
