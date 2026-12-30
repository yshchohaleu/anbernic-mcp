# USB checks on the handheld

Run 2026-12-29 on muOS 2606.0 (build db2a3bd0), RG40XX H, USB Function MTP, library MediaDevices 2.0.0 on Windows 11. Everything written went under `anbernic-usb-test` on SD1 and was removed afterwards.

## What the two sides report

| | USB | Web Dashboard |
|---|---|---|
| maker | `MustardOS` | |
| model | `RG40XX-H` | status: `Anbernic RG40-H`; `system/device/config/board/name`: `rg40xx-h` |
| SD1 | drive `\SD1`, total 22910566400 | `mmc`, total 22910566400 |
| SD2 | none inserted | none |

USB device id contains `VID_1D6B&PID_0100`. The status model name does not contain the USB model, so the two are matched on the board name file, which can be read without the code.

## Checks

1. **Each side sees the other's changes.**
   - Sent over USB, seen over Wi-Fi with the same size; deleted over USB, gone over Wi-Fi: **passed**.
   - Added over Wi-Fi, listed on a new USB connection with the same size; removed over Wi-Fi, not listed on a new one: **passed**.
2. **Renaming a part file** to `.zip`, `.bin`, `.cue`, `.m3u`, `.sh` and a long non-English name: **passed**. Each shows once, under the exact name, on the same connection, a new one, and over Wi-Fi.
3. **Stopping a copy from the PC** (64 MB, stopped after 10 MB): USB keeps working: **passed**, with two surprises.
   - The send call returned after 32 s, with `System.AggregateException`, not `OperationCanceledException`.
   - The half file (10379252 bytes) stayed on the card. The dashboard showed it; USB did not list it, said it did not exist, and could not delete it, on a new connection too. Sending one byte over its name made it visible again, and deleting it then took 12 ms.
4. **A copy outlasting the sleep timer:** **not run**, by choice. Idle sleep was off (`config/settings/power/idle_sleep` = `0`), so whether an idle sleep cuts off a copy is unknown.

## For the Windows library code

- A send reads the stream in 128 KB pieces and uses `Length` and `CanSeek`.
- Dot names are listed over USB.

## Reading over USB (2026-12-29, same handheld)

Numbered as in the design's "To check on the handheld".

1. **Large folders list the same:** names, sizes and kinds matched over USB and Wi-Fi (folders of 1555 and 1254 files). **The first listing over USB is slow:** 24 s and 36 s, against 0.3 to 0.4 s over Wi-Fi; a second listing on a new connection took about 0.5 s. Walking a folder tree of 2342 files in 57 folders took 79 s the first time.
2. **Dates:** USB gives local time with no zone (`DateTimeKind.Unspecified`); on 2800 files it was the Wi-Fi time plus the PC's offset from UTC. The handheld and the PC were in the same zone, so which of the two zones it follows was not told apart.
3. **Free space:** the same number on both sides.
4. **Reading back:** 10 MB just sent downloaded the same on the same connection and on a new one; a deleted file was gone from a listing on the same connection. **passed**
5. **Links:** none among 2614 folders and 11923 files on SD1 (no SD2 inserted). **passed**
6. **Deleting folders over USB:** asked without recursion, the library refused a folder with a file it could see. A folder holding only a half-copied file was listed as empty, **was deleted, and the half file went with it**. The handheld deletes whatever is in a folder; only the library's own listing guards it.
7. **A save the handheld just wrote:** the saves had been listed over USB before play. After play, 9 files had been written (2 new, 7 changed). All showed over USB with the same size, the same bytes and the current date (again Wi-Fi time plus 3600 s), including a rewritten save state of unchanged size. 95 files on both sides. **passed**
8. **Wi-Fi off:** with the dashboard not answering, USB listed the 95 save files in 2.7 s and read all of them in 10 s, each at its listed size. The PC is slow to find Wi-Fi silent by itself: the name still resolved and the connection attempt ran about 21 s before failing, so the design's 3 s limit is what keeps the wait short. **passed**

For the library code: `DownloadFile` writes 128 KB pieces; a missing file is `FileNotFoundException`; a refused folder delete is `IOException`.

## The finished server on the handheld (2026-12-30)

Same handheld and PC. The server was built from `0bc07c7` for the first checks and from `f5b4185` after the failure below; the two differ only in the messages about a given-up call. Changes were made to a made-up text file under `MUOS/save/file` and a made-up 32 KB Game Boy game, both removed afterwards.

| Check | Result |
|---|---|
| **Cable in, Wi-Fi off, never unlocked:** status, list, read a file and the end of a log | **passed** |
| Back up the saves (73 files, 55.8 MB) | **passed** |
| Install the game, which makes its ROMS folder | **passed** |
| Edit a text file | **failed once** (below), passed on a retry |
| Restore one save (the made-up one) | **passed** |
| Remove the game and its folder, keeping a copy on the PC | **passed** |
| Every plan said USB cable, no code was asked for, every result said what was not checked, no `.part` left | **passed** |
| No call waits noticeably | **not quite**: the restore took 12.8 s to plan; 4.7 s on a repeat that stops earlier |
| **Cable in, Wi-Fi on:** an edit | **passed**, nothing reported as unchecked |
| The same with a game running | **refused**, naming the game; file unchanged |
| **Cable out:** an edit | asked for the code, then `Done over Wi-Fi.`: **passed** |
| **Cable in, `ANBERNIC_USB=off`:** list and plan | over Wi-Fi: the plan said so, and with a wrong address nothing answered. No change was applied with it off |

Also seen: files the handheld wrote when a game started showed over the cable at once, on a new connection, and the part file left by the failure was removed over the cable with Wi-Fi off.

### The edit that did not return

With Wi-Fi off, one edit of an existing file deleted the old file, and then a cable call did not return within 5 minutes: the listing that checks the name is free, or the rename onto it. The new contents stayed under the part name and the old file was on the PC, as the message said.

It was **not reproduced**: 16 edits of dummy files by a throwaway program (the bare calls, and the server's own code, also alongside a backup and in new folders) and a retry with the server all passed. Since `f5b4185` the message names the call. **The cause is unknown.** An overwrite deletes before it renames, so if it happens again the file is missing from the card until the change is planned again.

### Copy times

- **Receiving:** 55.8 MB in 73 files took 11 to 14 s.
- **Sending:** not timed. Only small files were sent, and the time an apply takes includes waiting for the person to approve it.

## Replacing a file by setting the old one aside (2026-12-30)

Same handheld and PC, Wi-Fi on. A throwaway program used the server's own cable calls on made-up files under `anbernic-usb-test` on SD1, removed afterwards. One replace was: send the new contents under a part name, rename the old file to a dot name in the same folder, rename the part to the real name, check, delete the old file.

- **44 replaces** of a 16 byte text file (30), a 32 KB made-up save (6), a 4 MB file with a non-English name (5) and a file with a 184 character name (3): **all passed**. After each step every name was listed once with the right size, and the contents read back right. A new connection and Wi-Fi showed the same.
- **Putting the old file back** by renaming it again: **passed**.
- **Stopping between the two renames**, then finishing on a new connection: **passed**. Both files were there under their other names.
- **Renames:** 92, on average 36 ms, the longest 44 ms. No call hung.
- **A refused rename** (to `a:b.txt`): the library raised `COM Error 0x80004005` from `IPortableDeviceProperties.SetValues` and the file kept its name. So this refusal is reported. The library still throws away a plain "no" from a rename, so what a rename did has to be checked by listing.
- **The library refuses any path over 255 characters,** counted as `\SD1\folder\name`, before the handheld is asked. A name for the file set aside must be cut to fit, and a file whose path is longer cannot be reached over the cable.

## The fixed code on the handheld (2026-12-30)

Same handheld and PC, Wi-Fi on. A throwaway program ran the server's own code as of `3ba0961` (not the published server) on dummy files under `anbernic-usb-test` on SD1, removed afterwards.

| Check | Result |
|---|---|
| New files in new folders; 15 replaces of one file; names of 220, 27 and 25 characters (one not English), each replaced twice | **passed**, no `.part` or `.old` left, about 1.4 s a replace |
| A name the card refuses (`a:b.txt`) | **passed**: the change failed, said nothing was changed, and left nothing behind |
| The second rename of a replace made to fail by the program | **passed**: the old file was back under its name |
| That rename and putting the old file back both made to fail | **passed**: both files stayed whole and the message named both; the next change removed the new half and kept the old file; renaming it back restored it |
| 36 files in two folders copied (29 s), all replaced (52 s), removed with a copy on the PC (8 s) | **passed**, gone over the cable and over Wi-Fi |
| 183 replaces in a row (213 s) | **passed** |
| An open connection sees a file another program adds and removes | **passed** 3 times. Once before that it failed with `The handle is invalid` after the other program's delete; not repeated |

**Not tried:** installs and restores through their own planning, the published server itself, and a large folder (the ROM folders on this card hold 14 entries in all), so what the second read of one costs is not known.

### Calls that stall after a delete

Twice a cable call right after a delete took over four minutes and then succeeded:

- **266.8 s** after an old copy was deleted. The next call should have been asking the card's size, which that run did not log; the folder listing after it was fast.
- **253.0 s** on a delete that came straight after another delete (logged).

The edit that did not return (above) was also the first call after a delete. **The cause is unknown,** and it did not come back on demand: none in 183 replaces or in 30 runs of a new program each replacing once. As the code stands, a stall after the old copy is removed only delays the result, as the new file already has its name. A removal can stall between two files; by reading the code, past 5 minutes it would stop part way.

### Also seen

- **The cable was moved during a run,** just after an old copy had been deleted. The change was complete and Wi-Fi showed no old copy. By reading the code, its result would still have said that the old copy could not be removed: **not fixed.** The next two runs found no handheld on the cable, asked for the code over Wi-Fi and wrote nothing.
- **Wi-Fi checks often ran out of their 3 seconds** for about a quarter of an hour, so whether a game was running went unchecked, as the results said. Later all of 114 requests answered quickly. **The cause is unknown.** Asking about the game takes over a second at best: the status is read twice, a second apart.

## Windows keeps what it first saw of a file

Found and fixed 2026-12-30, same handheld and PC.

A play record that muOS had rewritten read over USB as 1430 bytes ending mid-object. The dashboard gave 2995, complete. The cable listed it as 1430 bytes with a date older than the rewrites.

- **Windows' MTP driver keeps an object's size and date, and a card's free room,** from when it first saw them, for as long as the handheld is on the cable, across connections. Opening with its cache off made no difference. Its own copy of a file stops at the size it keeps.
- **The handheld does not tell it of a file replaced by rename.** Read from the source of uMTP-Responder, which muOS's `mumtp` is based on; `mumtp`'s own source is not public. A file written in place is told of, and its size showed fresh.
- **Asked itself, the handheld answers with what is there now:** GetObjectInfo, GetPartialObject64 and GetStorageInfo, sent through Windows' MTP pass-through. What Windows names `o1F` is the object with handle 0x1F, and `sFFFF0001` the storage.
- GetObjectInfo takes about 22 ms. The handheld answers GetObjectPropList but ignores a depth of 1, so a folder cannot be asked about at once.
- A file replaced by a shorter one was wrong the other way, and the free room was off by 1.5 MB.

Before the fix this could lose data. In tests against a stand-in that remembers as Windows does, an edit wrote the cut-off text back, and a removal kept a cut-off copy and then deleted the file.

With the fixed code on the handheld, by a throwaway program:

| What was done | Result |
|---|---|
| The rewritten record read | **passed**: 2995 bytes, complete |
| A 180 MB file read in requests of 32 MB | **passed**: the same bytes as Windows' copy, 23.4 s against 22.9 s |
| A read given up after 2 s | **passed**: back after 4.3 s, and the cable answered afterwards |
| A file created, replaced by a longer and by a shorter one, and a 300 KB file copied, under `anbernic-usb-test` | **passed**, all removed |
| Every item listed, folder by folder, until the program's time limit | **passed**: 8099 items in 680 folders, none refused; 4 sizes that Windows had wrong |

**Cost:** with Wi-Fi off, listing a folder now takes about 22 ms a file more: some 36 s for the largest seen, of 1555 files. With Wi-Fi on, a folder of more than 100 is compared with the dashboard and only what differs is asked about.

**Not tried on the handheld:** the comparison with the dashboard, and the published server.
