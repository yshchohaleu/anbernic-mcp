# Changes over the USB cable: design

Date: 2026-12-29. Status: approved 2026-12-29.

Adds to [the main design](2026-12-28-anbernic-mcp-design.md) and [removing files](2026-12-28-anbernic-mcp-removal-design.md).

## Why

Every change needs the six-digit code. The unlock ends after 30 idle minutes, and whenever the handheld sleeps,
because muOS restarts the dashboard. With the cable in, the PC can write to the cards with no code.

The request: if the handheld is on USB, move files that way; otherwise use the dashboard, which stays the default.
This covers every change to the cards. The aim is no code while the cable is in. Speed is not an aim.

## Goals

- With the handheld on the cable, installing, editing, restoring and removing on the cards need no code.
- Without it, everything works as it does today.
- Keep today's promises: a copy that is cut off before it has all arrived leaves every file under its real name as it
  was; replaced and removed files are copied to the PC first; a removal never takes more than it showed.
- Every result says which way the change went.

## Non-goals

- Reading, planning and checking over USB. They stay on the dashboard, so Wi-Fi is still needed.
- USB on Linux.
- System files, an external USB drive and screenshots. These stay on the dashboard, with the code as today.

## Anti-goals

- A half-copied file under its real name.
- A change that changes route part way through.
- A rename onto a name that exists. Over USB it overwrites silently and leaves a second entry that returns wrong data.
- A Linux build that fails or behaves differently.

## Approaches

| Approach | Trade-off | Decision |
|---|---|---|
| All card changes over USB when plugged in | No code with the cable in, nothing secret on the PC. A second way of writing to keep up. | **Chosen** |
| Only new files over USB | Much less to build. Edits, restores and removals still need the code. | Not used |
| Reading over USB too | Part of the file work would go on without Wi-Fi. Most work, and USB listings are less to be trusted. | Not used |
| No USB: the PC works out the code from a copy of the handheld's secret | Less code, works on Linux and without the cable. The PC then holds a lasting key to the whole handheld, system files included. | Not used |
| Keep the unlock alive | Every sleep still ends it. | Not used |

## Which way a change goes

Decided once, when `apply_change` runs, before anything is written. USB is used only when all of these hold:

- The server runs on Windows, and `ANBERNIC_USB` is not `off`.
- A USB portable device is this handheld: made by `MustardOS`, the model the dashboard reports, and each card the
  change touches has the same capacity on both, to within a few megabytes.
- Everything the change writes or removes is on `mmc` (SD1 over USB) or `sdcard` (SD2), and none of it is a link.
- USB and the dashboard agree: what the change replaces or removes is there on both, files with the same size, and
  each new file name is on neither.

Otherwise, or if looking for the handheld fails in any way, the change goes over the dashboard and needs the unlock as
today. When the handheld is on the cable but a rule fails, the message says which.

A new USB connection is opened for each change and closed after it. The handheld rereads a folder each time it is
listed, so files changed over Wi-Fi should show (read in the source of its USB software; see the checks below).

A plan says in its details which way it expects to go. That is not part of the summary and approval is unchanged. If
the cable was pulled since the plan, `apply_change` asks for the code and the same plan can then be applied.

## Writing over USB

USB cannot move a file between folders, so the staging folder of the dashboard route does not work. Files are sent
next to where they belong under a temporary name and renamed.

**Install and restore**

1. Remove part files an earlier copy left in the folders about to be written, and the dashboard route's staging folder
   on those cards (the server's own folder, the only thing it removes with its contents).
2. Make the folders that are missing. Send each file into its folder as `.anbernic-<change id>-<number>.part`. The
   leading dot keeps it out of the game list.
3. After each file, check its size over the dashboard.
4. Copy the files being replaced to the PC and run the last checks, as today.
5. One file at a time, data before the files that name it: delete the old one, see that it is gone, rename the new one.

A failure before step 5 removes the part files and the folders this change made: nothing changed. A failure in step 5
stops, and names what is in place, what is not, and which old files are now only on the PC.

**Part files** are the server's own, and the one exception to the rule that it writes no name starting with a dot. One
left behind is removed by the next change, over either route, that writes to its folder. It counts as free room, as the
staging folder does today, and is never backed up as a save.

One thing is weaker than today. The dashboard replaces a file in one step; over USB, for a moment, neither the old nor
the new file has the name. If it breaks there, the old one is on the PC and the new one is in its part file.

**Edit.** The same steps for one file, comparing the contents, not only the size, before the old one is deleted.

**Removal.** Copies go to the PC over the dashboard, as today. Files are deleted over USB, each folder looked at again
over the dashboard just before. A folder is deleted only when empty; the server never asks for a delete that takes
contents with it. No unlock is asked for or renewed.

**While it runs.** Progress is reported as today, and says the copy is over USB and not to unplug. Cancelling before
files get their real names stops and cleans up; after that it is not possible, as today. Time limits are generous: in
the trial, deleting one half-copied file took 146 seconds.

## What the code no longer protects

With the cable in, an approved change is written without anyone reading the code off the screen. Plugging in takes its
place. `apply_change` still asks every time.

## Build

- The core stays `net10.0` and works out what to write; the dashboard route and the USB route carry it out.
- The USB code is a separate Windows project using MediaDevices 2.0.0 (MIT, no dependencies), referenced only when the
  server is built on Windows. The publish command and the published program's path stay the same.
- The README says: set the handheld's USB function to MTP, no code is needed with the cable in, do not unplug during a
  copy, and what `ANBERNIC_USB` does. Tool descriptions stop Claude asking for the code before a change needs it.

## Risks

- Pulling the cable during a copy crashed the handheld in the one time it was tried. The server can only warn.
- Sending over USB measured 5.6 MB/s. Sending over Wi-Fi has never been timed. If Wi-Fi turns out much faster, large
  installs are slower with the cable in; `ANBERNIC_USB=off` is the way out.

## To check on the handheld before building the rest

1. A file added or removed over the dashboard shows that way on a new USB connection.
2. Renaming a part file to its real name works for `.zip`, `.bin`, `.cue`, `.m3u` and `.sh`.
3. Stopping a copy from the PC leaves USB working.
4. A copy longer than the sleep timer is not cut off by sleep.

If 1 or 2 fails, the design comes back for another look.

## Testing

- Route choice and write steps run against a stand-in card that refuses what the real one does (sending over a file,
  moving, deleting a folder with contents) and fails the test on a rename onto an existing name. In the dashboard
  tests the stand-in works on the container's card, so the dashboard sees what it wrote.
- A failure at each step leaves what the message says it leaves.
- The full tests run on Windows and Linux, as today.
- The USB library itself is checked on the handheld, with the results in `docs/superpowers/notes`.

## Left to the builder

How the code divides between the two routes, the wording of messages, and the exact time limits.
