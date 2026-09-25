# Dashboard

The dashboard is the hands-on workflow: load a set of files from Hydrus, look each one up on SauceNAO or IQDB, check the matches yourself, and send the results back. Everything the [inbox monitor](monitor.md) does automatically can be done — and corrected — here.

## Memory

The **Memory** card near the top shows how much RAM Nanako is using and whether a local AI model is loaded. A loaded model is the biggest single user of memory — a large tagger takes a gigabyte or more — so it's unloaded after 10 minutes without use and loaded again the next time something is tagged. **Free memory** unloads it straight away and hands spare memory back to the system. See [Nanako is using a lot of memory](troubleshooting.md#nanako-is-using-a-lot-of-memory).

## Dry-run and LIVE

The switch above the result list decides whether anything is written to Hydrus.

- **Dry-run** — the default every time Nanako starts. Searches run normally, but every send button only reports what it *would* do.
- **LIVE — writes to Hydrus** — sends really add tags, associate URLs and queue downloads.

Keep it on dry-run until the matches look right.

## Query Hydrus

| Field | Meaning |
|---|---|
| Tags (one per line) | The Hydrus search. Defaults to `hatate:processing`, the queue the monitor fills. Any tag or `system:` predicate works. |
| File service / Tag service | The search domain (shown when your Hydrus version supports it). |
| Limit | Maximum number of files to load; `0` loads everything that matches. |
| Inbox only / Archive only | Restrict the search to inbox or archived files. |

Press **Query Hydrus** to load the files, then **Start search** to look them all up. Searches pause for the configured delay between requests (Settings → Search) to stay within the engines' limits; **Stop** ends the run.

The status line shows running totals — found, not found and rate limited — with a **Retry** button for the rate-limited ones.

## Reviewing a result

Click a file in the list to open it on the right.

- **Your copy and the match** appear side by side with dimensions, size and format. A green border and **✓ better** mark the better image.
- **Re-search: IQDB / SauceNAO** looks this one file up again with a specific engine.
- **Match** lists every candidate the engine returned. If the top match is wrong, pick another; the tags and the Case 1/Case 2 decision follow your choice.
- **Tags** are what will be sent. **✕** removes a tag from this result, **🚫** moves it to the *Ignored* list, and the box underneath adds your own tag.
- **Open booru page** and **Open source** open the match in a new tab.

List badges: `queued`, `found`, `found · Case 2`, `not found`, `rate limited`, `warning`, and `sent` once written.

## Sending to Hydrus

The coloured box above the tags explains what a send will do:

- **Case 1 — your copy is as good or better.** The tags are added to your existing file and the source URL is associated with it. Nothing is imported.
- **Case 2 — remote is better.** Only the URL is sent; Hydrus downloads the better copy and tags it with its own downloader.
- **Not found.** The not-found tag (plus any tags you added) goes onto your file.

[Tags and services](tags-and-services.md) explains which tag service receives each kind of tag.

**Auto-send** (Settings → Automation) sends each result as soon as its search finishes — but only while the dashboard is LIVE.

## Working on many files at once

Tick files in the list to limit the toolbar to them; with nothing ticked, the toolbar acts on every loaded file.

| Control | What it does |
|---|---|
| Bulk tag → Add / Remove | Adds or removes one tag on every file in scope, before sending |
| Search | Searches the files in scope |
| Send to Hydrus | Sends every file in scope |
| AI-tag / Send AI tags | Runs the [local AI tagger](ai-tagging.md) on the scope and sends its tags |

## Case 2 duplicates

After a Case 2 send, Hydrus downloads the better copy as a *new* file and your original stays behind. The **Case 2 duplicates** card tracks those downloads. Once they've imported, press **Reconcile**: Nanako marks each original and its replacement as a potential duplicate pair, so Hydrus's duplicate filter shows them together and you can delete the worse one. **Clear done** tidies the list.

This uses *After a Case 2 re-import, set the original as a duplicate* (Settings → Automation, on by default). Nanako never deletes the original itself.

## AI tagging a result

Each result has a **Local AI tagging** card, handy when no source was found. **Predict AI tags** lists the model's tags with their confidence; remove any you don't want, then **Send to ai_tags**. See [Local AI tagging](ai-tagging.md).
