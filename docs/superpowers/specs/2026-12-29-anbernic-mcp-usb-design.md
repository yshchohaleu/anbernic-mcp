# The cards over the USB cable: design

Date: 2026-12-29. Revised the same day: the first version, approved, used the cable only for writing. This version also
reads over it. Status: approved in outline 2026-12-29; this text awaits approval.

Adds to [the main design](2026-12-28-anbernic-mcp-design.md) and [removing files](2026-12-28-anbernic-mcp-removal-design.md).

## Why

Every change needs the six-digit code. The unlock ends after 30 idle minutes, and whenever the handheld sleeps,
because muOS restarts the dashboard. All file work also needs Wi-Fi. With the cable in, the PC can read and write the
cards with neither.

The request: if the handheld is on the cable, move and read files that way; otherwise use the dashboard. Extra checks
over Wi-Fi are welcome, but they must not block USB when Wi-Fi is off or no code was given. Speed is not an aim.

## Goals

- With the handheld on the cable, everything that works on the two cards works with Wi-Fi off and no code.
- A check that only Wi-Fi can make is made when Wi-Fi answers. When it does not, the work goes on and says what was
  not checked. Waiting to find that out costs seconds, not a long timeout on every call.
- Without the cable, everything works as it does today.
- Keep today's promises: a copy that is cut off before it has all arrived leaves every file under its real name as it
  was; replaced and removed files are copied to the PC first; a removal never takes more than it showed; passwords
  and tokens are hidden whichever way a file is read.
- Every change says which way it went.

## Non-goals

- USB on Linux.
- System files, the boot partition, a drive plugged into the handheld, screenshots and what is running, over USB.
  The cable does not carry them.

## Anti-goals

- A half-copied file under its real name.
- A USB operation that fails, or waits long, because Wi-Fi is off.
- A rename onto a name that exists. Over USB it overwrites silently and leaves a second entry that returns wrong data.
- A check that was skipped without saying so.
- A Linux build that fails or behaves differently.

## Approaches

| Approach | Trade-off | Decision |
|---|---|---|
| Read and write over USB when plugged in; Wi-Fi as a second opinion | Works with Wi-Fi off. Fewer checks then. The most work. | **Chosen** |
| Write over USB, read over the dashboard (the first version) | Every check is made. Wi-Fi is still needed for every change. | Replaced |
| Read over the dashboard when it answers, over USB only when not | The fullest checks. Which way a call goes then depends on a network time limit. | Not used: the request is to use the cable when it is there |
| No USB: the PC works out the code from a copy of the handheld's secret | Less code. Needs Wi-Fi, and the PC holds a lasting key to the whole handheld. | Not used |
| Keep the unlock alive | Every sleep still ends it. | Not used |

## What works with the cable in and Wi-Fi off

| Works | Needs Wi-Fi |
|---|---|
| Listing and reading files on both cards | `see_screen` (and the code) |
| Installing, editing, restoring and removing on the cards | Anything on `system`, `boot` or `usb` (and the code to write) |
| Backing up saves | Battery, versions and what is running, in `device_status` |
| Checking a game | Fetching the list of systems for the first time |

## Which way

Chosen for each tool call. USB is used only when all of these hold:

- The server runs on Windows, and `ANBERNIC_USB` is not `off`.
- A USB portable device is this handheld: made by `MustardOS`. When Wi-Fi answers, also the model the dashboard
  reports, with each card the same size on both, to within a few megabytes. When it does not, the maker is enough.
- The files are on `mmc` (SD1 over USB) or `sdcard` (SD2). Other storages are read and written over the dashboard.

When the handheld is on the cable but a rule fails, a change's plan and result say which.

**A plan and its way.** A plan is checked the way it was read, because the two sides may not report a file's date
alike. Writing goes over the cable whenever it is there. So:

- Planned over USB, cable pulled: plan it again.
- Planned over Wi-Fi, cable plugged in since: the same plan applies, and no code is asked for.

## Wi-Fi as a second opinion

A check over Wi-Fi stops something only when the dashboard answers and the answer says no. No answer, a time limit,
an error and a status that is not updating all count as "not checked".

The dashboard is given 3 seconds for each thing it is asked. One that does not answer in that time is not asked again
for 30 seconds. What a slow Wi-Fi cannot be asked in that time counts as not checked.

| Check | When Wi-Fi says no | When Wi-Fi does not answer |
|---|---|---|
| No game is running (edits, removals, restores) | Refused, as today | Goes on: "not checked that no game is running" |
| The cabled device is this handheld | The change and the reading use Wi-Fi | The maker is trusted |
| Both show the same files to be replaced or removed | Refused: replug the cable and plan again | Goes on |
| A copied file arrived, a removed one is gone, a folder to delete is empty | Treated as USB saying so | USB's answer stands |

## The list of systems

`plan_install` and `check_game` need the handheld's list of systems, which only the dashboard gives. The last list it
gave is kept on the PC and used when Wi-Fi does not answer. With none kept, they say to turn Wi-Fi on once.

## Reading over USB

- One connection per tool call, closed after it.
- A file is found ignoring letter case, as on the card.
- The library leaves out what it fails to read of a folder and says nothing, so a folder is listed until two reads in
  a row name the same things. What fails every time stays unseen.
- There is no reading part of a file: `read_file` fetches all of it and keeps the part asked for. Comparing contents
  fetches the whole file, as it does today.
- A half-copied file left by a stopped copy is not listed over USB. It takes room until it is cleared.

## A call that gets no answer

The library runs every call of the process on one thread. A call given up after its time (5 minutes; 30 seconds to open
the connection) still runs when it can. Until it ends no other is made: each says the cable is still busy. Each call
either looks or changes one thing, so one given up never goes on to a second change. After one that changes something,
the result says it could not be told whether it was done.

## Writing over USB

USB cannot move a file between folders, so the staging folder of the dashboard route does not work. Files are sent
next to where they belong under a temporary name and renamed. Every step is checked over USB, and again over Wi-Fi
when it answers.

**Install and restore**

1. Remove part files an earlier copy left in the folders about to be written, and the dashboard route's staging folder
   on those cards (the server's own folder, the only thing it removes with its contents).
2. Make the folders that are missing. Send each file into its folder as `.anbernic-<change id>-<number>.part`. The
   leading dot keeps it out of the game list.
3. After each file, check its size.
4. Copy the files being replaced to the PC and run the last checks.
5. One file at a time, data before the files that name it. A new file is renamed to its name. Where one replaces a file:
   rename the old one to `.anbernic-<change id>-<number>-<its name>.old`, rename the new one to the name, then delete
   the old one. After each rename the folder is looked at: the handheld can refuse a rename without saying, and report
   one it made as failed. A folder under the name is refused.

A failure before step 5 removes the part files and the folders this change made: nothing changed. A file whose send
was stopped is removed by its name, without needing to see it (send one byte over it, delete). In step 5, when the new
file cannot be named, the old one is renamed back and that file is as it was. When that cannot be done either, or it
cannot be told what happened, the change stops and names the files on the card and the copy on the PC. An old file that
cannot be deleted does not fail the change: the result names it.

**The server's own names**, part files and files set aside, are the one exception to the rule that it writes no name
starting with a dot. A part file left behind is removed by the next change that writes to its folder, if it can be seen.
A file set aside is deleted only right after its replacement is in place, never later: it may be the only whole copy on
the card. Neither is backed up as a save. The old name in one set aside is cut where the path would pass the 255
characters the library takes.

One thing is weaker than today. The dashboard replaces a file in one step; over USB it takes two renames, and between
them neither file has the name. If it breaks there, both are on the card and the old one is on the PC too.

**Edit.** The same steps for one file, reading it back and comparing the contents before the old one is renamed.

**Removal.** Copies go to the PC, then files are deleted, each folder looked at just before and once after its files
have gone. A folder is deleted only when it is listed as empty. A removal that would go through a link is made over Wi-Fi only; without Wi-Fi, links
cannot be told apart, and the cards are expected to hold none (check 5 below).

**While it runs.** Progress is reported as today, for removing too, and says it is over USB and not to unplug. Cancelling before
files get their real names stops and cleans up; after that it is not possible. Time limits are generous: in the trial,
deleting one half-copied file took 146 seconds.

## What is weaker with Wi-Fi off

- Nobody can tell that a game is running. An open game may save over a restored save when it closes, or be using
  files that are being removed.
- "Is it this handheld" rests on the maker's name alone.
- Leftovers of an earlier stopped copy are invisible. They wait for Wi-Fi.
- A folder that holds only such a leftover looks empty. Deleting it may take the leftover with it (check 6).

## What the code no longer protects

With the cable in, an approved change is written without anyone reading the code off the screen. Plugging in takes its
place. `apply_change` still asks every time.

## Build

- The core stays `net10.0`. Reading and writing each have a dashboard way and a USB way behind one interface.
- The USB code is a separate Windows project using MediaDevices 2.0.0 (MIT, no dependencies), referenced only when the
  server is built on Windows. The publish command and the published program's path stay the same.
- The README says: set the handheld's USB function to MTP, neither Wi-Fi nor a code is needed with the cable in, do
  not unplug during a copy, what is not checked without Wi-Fi, and what `ANBERNIC_USB` does. Tool descriptions stop
  Claude asking for the code, or for Wi-Fi, before something needs it.

## Risks

- Pulling the cable during a copy crashed the handheld in the one time it was tried. The server can only warn.
- USB may not show the cards as faithfully as the dashboard. Without Wi-Fi nothing catches that; the checks below
  look for it first.
- Sending over USB measured 5.6 MB/s and reading 7.4 MB/s, the same as reading over Wi-Fi. Listing a large folder
  over USB has not been timed.

## To check on the handheld

Done, all passed: each side shows the other's changes; renaming a part file works; stopping a copy leaves USB working
(`docs/superpowers/notes/usb-handheld.md`).

Before reading over USB is built:

1. A large folder lists the same names and sizes over USB as over Wi-Fi, and in a time a person would accept.
2. A file's date over USB, compared with Wi-Fi's.
3. A card's free space over USB, compared with Wi-Fi's.
4. A file just sent reads back the same, on the same connection and on a new one.
5. Neither card holds a link.
6. Deleting a folder that holds only a half-copied file: what happens.
7. A save the handheld has just written shows over USB with its size.
8. With Wi-Fi off, listing and reading over USB work, and how long the PC takes to find Wi-Fi silent.

If 1, 4 or 7 fails, the design comes back for another look.

## Testing

- Reading, route choice and write steps run against a stand-in card that refuses what the real one does and fails the
  test on a rename onto an existing name. In the dashboard tests the stand-in works on the container's card. It can
  leave a call unanswered and carry it out later, ignore a rename, report a done one as failed, and refuse a long path.
- Wi-Fi off is a dashboard client that gets no answer: every USB operation still works, within a time limit.
- A failure at each step leaves what the message says it leaves.
- The full tests run on Windows and Linux, as today.
- The USB library itself is checked on the handheld, with the results in `docs/superpowers/notes`.

## Left to the builder

How the code divides between the two ways, the wording of messages, where on the PC the list of systems is kept, and
the exact time limits.
