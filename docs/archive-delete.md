# Archive/delete filter

The archive/delete filter is Hydrus's inbox-triage filter rebuilt for the browser and designed for phones. Files come up one at a time and you flick each one away: keep it, trash it, or leave it for later.

Open it from **Archive/Delete** in the sidebar, or from [Browse](browse.md#triaging-results) to work through your current results.

## Starting a session

| Option | Default | Meaning |
|---|---|---|
| Query | `system:inbox` | Which files to review — same syntax as [Browse](browse.md#searching) |
| File service | default | The search domain |
| Sort by / Order | Import time, newest first | The order files are shown in |
| Max files | 500 | How many files one session loads |
| Decide `title:` groups as one | on | A comic (files sharing a [group namespace](browse.md#grouping-comics-and-multi-page-posts) value) becomes a single card |
| Preview max edge | 2048 px | Larger still images are shown downscaled so they load quickly; `0` always shows the original |

Press **Start filter**. Files already in the Hydrus trash are never included.

## Deciding

| Action | Touch | Keyboard | Button |
|---|---|---|---|
| Archive | Swipe right | <kbd>→</kbd> or <kbd>A</kbd> | ✓ Archive |
| Delete | Swipe left | <kbd>←</kbd>, <kbd>D</kbd> or <kbd>Delete</kbd> | ✕ Delete |
| Skip | Swipe up | <kbd>↑</kbd> or <kbd>S</kbd> | ↑ Skip |
| Undo | — | <kbd>Z</kbd> or <kbd>Backspace</kbd> | ↶ Undo |
| Previous / next page of a comic | ‹ › | <kbd>,</kbd> / <kbd>.</kbd> | |
| Show details — size, dimensions and type in the top bar; tags beside the image | ⓘ | <kbd>I</kbd> | |
| Review and commit | Commit | <kbd>Enter</kbd> | |
| Leave (decisions are kept) | ✕ | <kbd>Esc</kbd> | |

The card follows your finger and shows ARCHIVE, DELETE or SKIP as you drag; let go before the threshold and it snaps back. Dragging with a mouse works on desktop too.

- **Archive** takes the file out of the inbox.
- **Delete** sends it to the Hydrus trash.
- **Skip** leaves it untouched (still in the inbox) and moves on.

Videos play muted — tap the sound chip to unmute. A comic card shows its page count; page through it first if you like, and the decision applies to every page.

## Nothing is written until you commit

Just like in Hydrus, decisions are only **queued**. Press **Commit** at the top right whenever you like — you don't have to finish the queue first:

1. The review sheet shows how many files will be archived and how many deleted.
2. Every card marked for deletion appears as a thumbnail. **Tap one to keep it** — it becomes a skip.
3. Press **Commit**, and Nanako archives and trashes the marked files in Hydrus.

Committed cards leave the queue and anything you haven't reviewed stays, so you can commit in chunks. Deleted files go to the Hydrus **trash** with the reason *Deleted in Nanako's archive/delete filter*, and can be restored in Hydrus until the trash is emptied.

Changed your mind? Leave the filter (✕) and press **Undo last commit** on the start page: archived files go back to the inbox and deleted files are restored from the trash.

## Using it on a phone

Open Nanako in your phone's browser at the same address you use on your computer, and choose **Archive/Delete** from the ☰ menu.

- **Your session is kept on the server.** Locking the screen, switching apps or reloading the page loses nothing — come back and you're on the same card. Uncommitted decisions last until you commit or discard them, or until the container restarts.
- A lost connection shows a *Reconnecting…* banner at the top of the screen. If the old connection can't be recovered, the page reloads itself and picks up where you were.
- Big images arrive downscaled (see *Preview max edge*), and the next image loads in advance so swipes feel instant.

## Permissions

Archiving and deleting need the Hydrus API permission **Import and delete files** — see [API permissions](getting-started.md#api-permissions). If a commit fails, the review sheet explains why and keeps every decision so you can try again.
