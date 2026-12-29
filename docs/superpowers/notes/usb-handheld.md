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
