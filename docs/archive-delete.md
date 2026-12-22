# Archive/delete filter

The archive/delete filter is Hydrus's inbox-triage filter rebuilt for the browser and designed for phones. Files come up one at a time and you flick each one away: keep it, trash it, or leave it for later — tagging as you go if you like.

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

The **While filtering** card below it sets the [tag service](#tagging-while-you-filter) typed tags go to and whether archiving [clears status tags](#clearing-status-tags-on-archive).

Press **Start filter**. Files already in the Hydrus trash are never included.

## Deciding

| Action | Touch | Keyboard | Button |
|---|---|---|---|
| Archive | Swipe right | <kbd>→</kbd> or <kbd>A</kbd> | ✓ Archive |
| Delete | Swipe left | <kbd>←</kbd>, <kbd>D</kbd> or <kbd>Delete</kbd> | ✕ Delete |
| Skip | Swipe up | <kbd>↑</kbd> or <kbd>S</kbd> | ↑ Skip |
| Undo the last decision | Swipe down | <kbd>↓</kbd>, <kbd>Z</kbd> or <kbd>Backspace</kbd> | ↶ Undo |
| [Favorite](#favorites) | — | <kbd>F</kbd> | ♡ Favorite |
| Previous / next page of a comic | ‹ › | <kbd>,</kbd> / <kbd>.</kbd> | |
| Jump to the tag box | 🏷 | <kbd>T</kbd> | |
| Queue a [quick tag](#quick-tags) | — | its key, e.g. <kbd>PgDn</kbd> | |
| Scan with the local model | — | <kbd>G</kbd> | ✨ Local |
| Scan with the LLM | — | <kbd>L</kbd> | 🌐 LLM |
| Show size, dimensions and type in the top bar | ⓘ | <kbd>I</kbd> | |
| Review and commit | Commit | <kbd>Enter</kbd> | |
| Leave (decisions are kept) | ✕ | <kbd>Esc</kbd> | |

The card follows your finger and shows ARCHIVE, DELETE, SKIP or UNDO as you drag; let go before the threshold and it snaps back. Dragging with a mouse works on desktop too.

- **Archive** takes the file out of the inbox.
- **Delete** sends it to the Hydrus trash.
- **Skip** leaves it untouched (still in the inbox) and moves on.

Videos play muted — tap the sound chip to unmute. A comic card shows its page count; page through it first if you like, and the decision applies to every page.

## Tagging while you filter

The **tag panel** sits beside the image on a wide screen, and is a sheet you open with 🏷 (or <kbd>T</kbd>) on a phone.

On a phone the sheet sits **under** the image rather than over it, so the image shrinks to stay in view — even with the keyboard open. While you type, nothing moves: suggestions, queued tags and the file's own tags take turns in the same space. Tap a suggestion to add it and keep typing, tap one of the file's tags to remove it (tap again to keep it), **✓** to archive and go straight on to the next image, or **Done** to put the keyboard away. The sheet keeps to the essentials: the tag box, [quick tags](#quick-tags) and queued chips. **More ▾** opens the rest — the AI scanners and options, the tag service, and the file's current tags. The 🏷 button shows how many tag changes the card has queued.

- Start typing and Hydrus suggests matching tags with their counts. <kbd>↓</kbd> and <kbd>↑</kbd> move through the list, <kbd>Enter</kbd> adds the highlighted one, and clicking a suggestion adds it too.
- <kbd>Enter</kbd> with text in the box adds exactly what you typed, so new tags work as well.
- **<kbd>Enter</kbd> on an empty box archives the card**, which makes the usual loop `T`, type, <kbd>Enter</kbd>, <kbd>Enter</kbd> — tag it and move on without touching the mouse.
- <kbd>Esc</kbd> closes the suggestions, and again returns you to the image so the decision keys work.

Queued tags show as chips under the box; ✕ removes one. On a comic card the tags apply to **every page**.

Like the decisions, tag changes are only queued — they're written by the same **Commit**. Typed tags go to the tag service picked under *While filtering* (falling back to the Browse tag editor's service, then your destination tag service). Cards you delete are never tagged or untagged.

### Quick tags

Quick tags are one-key tags for things you mark over and over — out of the box, <kbd>PgDn</kbd> queues `reaction:unsorted`, for sorting reaction images later. The tag panel's hint line lists your quick tags and their keys.

- Press the key to queue the tag on the card on screen. It appears with the other queued chips and is written on Commit, to the same tag service as typed tags.
- Press it again to un-queue it (or use the chip's ✕).
- The keys don't fire while you're typing in the tag box — press <kbd>Esc</kbd> first. They need a keyboard, so they're for desktop use; on a phone, type the tag instead.

Set them up under Settings → [Archive/delete](settings.md#archivedelete): any number of tags, each with an optional key. A key the filter already uses takes the quick tag's meaning instead — <kbd>PgDn</kbd> normally moves to the next page of a comic, and <kbd>,</kbd> / <kbd>.</kbd> still do that.

### Removing tags a file already has

The file's current tags are listed under **On this file** at the bottom of the panel. Press the ✕ beside one to queue its removal: it turns red and struck through, and also appears among the queued chips. ↶ keeps it after all, as does typing the same tag again. On a comic card the removal applies to every page that has the tag.

Hydrus can only remove tags from **local** tag services. If a tag comes only from a remote service such as the PTR, or only appears because of a sibling or parent, the commit leaves it in place and says so.

## AI scan

Two scanners can suggest tags for the card you're looking at, and both queue their suggestions like any other tag.

- **✨ Local** (<kbd>G</kbd>) runs the local [ONNX tagger](ai-tagging.md). Suggestions are green and show their confidence on hover; they're written to the **AI tag service**.
- **🌐 LLM** (<kbd>L</kbd>) asks the vision model configured on the [AI Vision](ai-vision.md) tab — LM Studio, Ollama, OpenRouter, whatever you've set up there. Suggestions are purple and go to Vision's tag service (the AI tag service by default). It uses the same prompt, model, image size and logging as the Vision tab, so every answer also shows up under **Logs → AI Vision**.

The LLM reads the `TAGS:` line of its answer, exactly like the Vision tab. If a prompt doesn't produce one, the panel shows what the model said instead so you can adjust the prompt.

Under **AI options** in the panel:

| Option | Default | |
|---|---|---|
| Local model | the one selected in Settings | Switches the active ONNX model everywhere the local tagger runs |
| Apply the AI whitelist | on | Off shows every tag above the model's confidence threshold, not just `character:` / `series:` |
| LLM model | the AI Vision model | ↻ loads the list from your endpoint; changing it changes the Vision tab's model too |
| LLM prompt | the AI Vision prompt | Or pick one of your saved [Vision templates](ai-vision.md#prompts-and-templates) — a tag-focused one works best here |
| Scan every card automatically | off | Local or LLM, run as each card comes up. Handy on a desktop; on a long queue it costs time (and tokens, for the LLM) |

## Clearing status tags on archive

*Remove `nanako:processing` and `nanako:not found` from files I archive* (in the **While filtering** card) clears those workflow tags from the files a commit archives — once you've triaged a file it has left the tagging queue, so its status tags are stale.

It only touches archived files, only tags they actually carry, and only **local** tag services. The commit sheet tells you how many files it will affect.

## Favorites

**♡ Favorite** (<kbd>F</kbd>) marks the card on screen as a favorite, and pressing it again takes that back. Then decide as usual: it doesn't archive the file by itself. A filled ♥ also shows on files that are already favorites. On a comic card it applies to every page.

It's queued like everything else and saved on Commit. Cards you delete are never made favorites.

In Hydrus a favorite is a *like* in a like/dislike rating service. Nanako uses the one with "fav" in its name; if you have several, choose under *While filtering* on the start page. The button is hidden if you have none. The API key needs the **edit file ratings** permission, and Nanako tells you when it's missing.

## Nothing is written until you commit

Just like in Hydrus, decisions are only **queued**. Press **Commit** at the top right whenever you like — you don't have to finish the queue first:

1. The review sheet shows how many files will be archived, deleted, tagged, have tags removed, and be cleared of status tags.
2. Every card marked for deletion appears as a thumbnail. **Tap one to keep it** — it becomes a skip.
3. Press **Commit**, and Nanako archives, trashes and tags the files in Hydrus.

Committed cards leave the queue and anything you haven't reviewed stays, so you can commit in chunks. Deleted files go to the Hydrus **trash** with the reason *Deleted in Nanako's archive/delete filter*, and can be restored in Hydrus until the trash is emptied.

Changed your mind? Leave the filter (✕) and press **Undo last commit** on the start page: archived files go back to the inbox and deleted files are restored from the trash. Tags and favorites that commit wrote stay — remove those in [Browse](browse.md#managing-tags) if you need to.

## Using it on a phone

Open Nanako in your phone's browser at the same address you use on your computer, and choose **Archive/Delete** from the ☰ menu.

- **Your session is kept on the server.** Locking the screen, switching apps or reloading the page loses nothing — come back and you're on the same card. Uncommitted decisions and tags last until you commit or discard them, or until the container restarts.
- A lost connection shows a *Reconnecting…* banner at the top of the screen. If the old connection can't be recovered, the page reloads itself and picks up where you were.
- Big images arrive downscaled (see *Preview max edge*), and the next image loads in advance so swipes feel instant.

## Permissions

Archiving and deleting need the Hydrus API permission **Import and delete files**; tagging needs **Edit file tags** — see [API permissions](getting-started.md#api-permissions). If a commit fails, the review sheet explains why and keeps every decision so you can try again.
