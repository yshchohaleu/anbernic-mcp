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
