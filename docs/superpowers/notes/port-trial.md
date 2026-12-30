# Port trial on the handheld

Task 1 of [the stage 2 plan](../plans/2026-12-28-anbernic-mcp-stage2-port-tools.md). Started 2026-12-30.
Anbernic RG40-H, muOS 2606.0 Andromeda (build db2a3bd0).

The trial port is in `trial/`: `trial.c` prints a numbered line each second (and stops by itself after 10 minutes),
and `AnbernicTrial.sh` starts it the way PortMaster ports start. The program is built into `trial/bin/`, which git
ignores:

```bash
docker run --rm --platform linux/arm64 -v "${PWD}/trial:/t" ubuntu:22.04 sh -c "apt-get update && apt-get install -y gcc libc6-dev && mkdir -p /t/bin/anbernictrial && gcc -O2 -o /t/bin/anbernictrial/trial.aarch64 /t/trial.c"
```

## Known before the run

| What | Result |
|---|---|
| Built program | AArch64, needs glibc 2.34 at most |
| Launch script in an arm64 container, with stand-ins for PortMaster | `log.txt` grows; `gptokeyb` is given `trial.aarch64` |
| File system of SD1 | exFAT (`device/config/storage/rom/type`) |
| `MUOS/PortMaster/libs/` | `mono-6.12.0.122-aarch64.squashfs`, `weston_pkg_0.2.squashfs` |
| PortMaster's folder | `control.txt` sets `/mnt/mmc/MUOS/PortMaster`; `directory` comes from the script's own path |
| `running` in the menus | `{"process":"muxfrontend","module":"muxlaunch","elapsed":null,"content":null}` |

## Handheld settings

Configuration, Connectivity, Web Services, Web Dashboard: Authentication enabled, Remote View Privacy enabled,
Remote View `Live`, Remote Controls enabled, Device Input Priority enabled.

## First runs, 2026-12-30

The whole `trial/` folder was copied to `ports/trial` on the card, so the program was at
`ports/trial/bin/anbernictrial/` and not at `ports/anbernictrial/`. muOS recorded two launches, each 0 seconds long,
and no `log.txt` was written. The same script, run in an arm64 container with the folder misplaced that way, fails to
enter the folder, cannot create the log, does not find the program and ends at once. None of the checks below was
reached.

Then `ports/trial` was renamed to `ports/anbernictrial`, which leaves the program two folders too deep, at
`ports/anbernictrial/bin/anbernictrial/`. This time the script entered its folder and wrote `log.txt`
(`./trial.aarch64: No such file or directory`, status 127), so the log redirect works on this card.

`trial.aarch64` was then copied into `ports/anbernictrial/` from the PC over the cable, with Windows' own copy, and
read back with the same SHA-256. The server's tools cannot place a port's files until stage 2 is built.

What this means for stage 2:

- Presses from the page reach a running port, so the plan's reason to stop before Tasks 6 and 7 has not come up.
- The spec counts on the handheld refusing presses while its buttons are in use. From source that lasts only 1.8 s
  after each press, so a single press followed by a pause does not close the button window.
- A play record read over the cable came back as 1430 of its 2995 bytes, with its old size and date: the cable gives a
  stale size for a file the handheld has rewritten. `port_status` must not rely on such a read.
- The browser used could not show Remote View's live stream and fell back to a picture every 30 s; one capture failed
  around the launch, cause unknown.
- A launch script whose program is missing fails without a word. A generated script should test for its program and
  leave a message where it can be read.
- muOS records `"ended": "error", "exit": 1` for ports that work too (seen on a port with sessions of several
  minutes): `script/launch/ext-general.sh` ends on a test that is false for any 64-bit port. Do not read a port's
  success from that field. The session `length` in `MUOS/info/track/*.json` does tell the runs apart.

## Checks

| Check | Result | What was seen |
|---|---|---|
| Buttons on the Remote View page move through the menus and launch the port | Not confirmed | The port ran, but it was not said whether it was started from the page or with the handheld's buttons |
| `log.txt` grows: the script and the 22.04 program run from this card | Pass | It grew between two reads, past `trial line 49`. The program ran with no `chmod`, after being copied over the cable |
| select+start pressed remotely quits the port | Pass, on a later try | The first try did nothing, cause unknown. Later tries quit it (as reported; muOS records runs of 11 and 2 seconds, the last ending with status 143). select+start on the handheld also quits it |
| Holding a physical button makes the page's presses fail | Not settled | A page press while L1 was held "did nothing", which this port would show either way. From muOS's source, not observed: the page is refused for 1.8 s after a button goes down and while a stick moves, not for as long as a button is held (`module/muweb.c`, `input/common/uinput.c`) |
| `running` while the port runs | Recorded | `{"process":"trial.aarch64","module":"","elapsed":null,"content":{"name":"AnbernicTrial","system":"External - Ports","core":"external"}}` |
