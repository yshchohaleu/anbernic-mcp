# Removing files from the handheld: design

Date: 2026-12-28. Status: approved 2026-12-28. Built; not yet tried on the handheld.

Adds to [the main design](2026-12-28-anbernic-mcp-design.md) and replaces its "No deleting" rule.

## Why

The server can put files on the handheld but not take them off, so test installs and unwanted games stay on the card until someone deletes them by hand.

## Goals

- Remove files and folders from a card, seeing every item and the total size first.
- Keep a copy on the PC of whatever is removed, unless the person asks to skip it.

## Non-goals

- A one-step undo. A copied game can be installed again from the copy; other files go back by hand. The server does not write names that start with a dot, so a hidden folder goes back by hand too.
- Working out which files make up a game. Claude lists the folder and names them.
- Removing anything from `system` or `boot`, including settings files created there with `plan_edit`.
- Emptying or pruning the PC copies.

## Anti-goals

- Anything removed that was not there when the plan was shown.
- Anything removed without a finished copy, when a copy was asked for.
- A game left in the menu with some of its files gone after Wi-Fi drops.

## Approaches

| Approach | Trade-off | Decision |
|---|---|---|
| Copy to the PC, then delete | Frees space and keeps a copy. A big game takes a while to copy. | **Chosen** |
| Move to a trash folder on the card | Instant. Frees no space until the trash is emptied, which needs deleting anyway. | Not used |
| Delete for good | Fastest. A mistake cannot be undone. | Only when asked for, per removal |

## How it works

One new tool, `plan_remove(root, paths, keep_copy = true)`. It only reads. `apply_change` carries the plan out, with the same prompt, 15-minute limit and unlock as every other change.

**What can be named.** Files and folders on `mmc`, `sdcard` and `usb`. Refused, ignoring letter case:

- the card itself;
- a folder directly at the top of a card, such as `ROMS`, `MUOS` or `ports`;
- a folder directly inside `MUOS`, such as `save`, `bios` or `pickles`;
- a name starting with a dot. Hidden items inside a named folder go with the folder.

Saves and save states stay when a game is removed, unless they are named.

**The plan** lists each file with its size, up to 500, then the count and size of the rest by folder. A missing path stops the plan. So does too little room on the PC for the copies.

**The approval line** says what happens to the copy before it names anything, so shortening a long line never cuts that off:

- `Remove 5 files (600 MB) from mmc, keeping a copy on this PC: ...`
- `Remove 5 files (600 MB) from mmc, NO COPY KEPT: ...`

**Applying:**

1. Check that the handheld is in its menus with nothing running, then that the files, sizes and dates match the plan.
2. Copy everything to `<backup dir>\removed\<date-time>\<root>\<path>`. A copy counts when it arrived whole and its size matches. Two files never share one copy, even if Windows would give them the same name. If any copy fails, nothing is removed and what was copied is deleted from the PC. Links are not copied: removing one leaves what it points to. The unlock is renewed while copying.
3. Check step 1 and the unlock again, because copying takes time. If this refuses, the finished copies stay and the answer says where.
4. Delete the files that name others first (`.m3u`, `.cue`, `.gdi`, `.sh`), then the rest. Each folder is listed again just before its files are deleted; a file that has changed since the plan is left, and the answer says so.
5. Delete a folder only once it is empty. The dashboard deletes a folder with everything in it, so anything that appeared since step 3 stays, and the answer says so.

Cancelling during the copy removes nothing and leaves no copy. Once deleting starts it runs to the end. If the connection drops part way, the answer says what is gone and what is left, and a new plan finishes the job.

## Also changes

- The README sentence and the main design's line saying the server deletes only its staging folder.
- The tool tables in both.

## Testing

Against the real dashboard in Docker: each refusal, in mixed letter case; a folder with a hidden folder inside, copied and removed; a file added between plan and apply; a dropped connection while copying and while deleting; both approval lines.

**Check first:** that the dashboard deletes files inside a hidden folder one by one. Its source suggests it does, but this has not been tried. If it does not, such a folder is deleted whole, straight after a fresh listing that matches the plan.

## Before real use

The handheld check "the permission prompt shows the summary line" is still "Not run". Removal is not used on the real handheld until it passes, because that line is the main safeguard. Then try it on the dummy two-disc install.

## Calls made for you, please check

- Which folders are protected.
- The 500-file limit on the listing.
- Refused while a game is running.
- Saves stay behind.
- No real use until the prompt check passes.

## Left to the builder

Class and method design, message wording beyond the two lines above, test data.
