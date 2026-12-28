# Stage 1 handheld check

Started 2026-12-28. Anbernic RG40-H, muOS 2606.0 Andromeda (build db2a3bd0), Windows PC on the same network. Stage 2 waits until this passes. No check failed.

| Check | Result | What was seen |
|---|---|---|
| `muos.local` resolves from the PC | Pass | It resolves to a LAN address, and the server connects with `ANBERNIC_URL` unset. |
| `device_status` in the menus | Pass | `screen` is `muxfrontend`, no running game. |
| `device_status` in a game | Pass | With a PS1 game running: `screen` is `muxretro`, `running_game` is `In Cold Blood`, `running_system` is `Sony PlayStation`. |
| A two-disc install is one entry, and the move is quick | Pass | Two 300 MB dummy discs installed: 5 files in `ROMS/Sony Playstation`, staging folder gone afterwards. The PS1 list shows one entry, `Anbernic Test`. The move was not timed on its own; the whole run, approval included, took about two minutes at most. |
| `see_screen` is the right way up, and withheld on the code screen | Pass | Withheld on the code screen, with a message saying to leave that screen. From the main menu it showed the menu the right way up at 640x480. |
| The backup holds the saves of a game just played | Pass | After playing In Cold Blood, backup `2026-12-28_223820` holds the new slot 1 save state and the autosave written on quit. All 70 files match their manifest hashes. A backup taken while the game still ran warned about it. No memory card save was made in this run. |
| `check_game` used the card's PortMaster cache | Pass | Source was "PortMaster's list on the card", dated 2026-12-27T19:30:08Z, matching the cache file on the card. |
| The permission prompt for `apply_change` shows the summary line | Pass | Yury, asked whether a prompt appeared before the dummy install showing its summary line, said yes. |
| Wi-Fi drop during an install on a nearly full card | Pass | A 3.4 GB two-disc dummy install with 4.1 GB free; Wi-Fi disconnected on the handheld during disc 2. `apply_change` failed, saying nothing on the handheld was changed and to plan it again. The PS1 folder held none of the new files. Disc 1 (about 1 GB) and both `.cue` files stayed in the staging folder; the half-sent disc 2 did not. A retry plan was accepted with only 3.1 GB free, so the leftovers were counted. The retry was not applied. |
| A file that differs only in letter case | Pass, see note | `plan_edit` on `in cold blood.m3u` found the existing `In Cold Blood.m3u`. `plan_install` with lower-case names refused without `overwrite`. With it, the card still had one file per name, under the old capitalised names, with the new contents. All five old files were copied to the PC; the four disc files match the originals. |
| Removal with a PC copy | Pass | 2026-12-29: a 2 MB two-disc dummy was installed, then its five files were removed with `plan_remove`. Afterwards the PS1 folder held only the two real games, and all five copies under `removed\20261229-000808` matched the originals by hash. Not checked: whether the entry left the on-screen game list. |

## Letter-case note

After that replacement, the files keep their capitalised names while the new `.m3u` and `.cue` name them in lower case. Not checked: whether the game list still shows one entry, and whether the game would start. The dummy discs cannot start.

## After a dropped copy

The leftovers take card space until the next install removes them, and the error message does not mention them. The unlock session also ended when Wi-Fi was reconnected.

## Disc layouts

The game already on the card, `ROMS/Sony Playstation/In Cold Blood`, is a folder holding `In Cold Blood.m3u` and a `.hidden` folder with the discs. `plan_install` puts the discs next to the playlist in the system folder instead. muOS shows both layouts as a single game, so no change is needed.

Test installs can be taken off the card with `plan_remove`.
