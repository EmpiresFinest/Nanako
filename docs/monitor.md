# Inbox monitor

The monitor is Nanako's background automation. On a timer, it finds new untagged files in your Hydrus inbox and runs them through the same search-and-send pipeline as the [dashboard](dashboard.md). No browser tab needs to stay open.

## Safety switches

These live on the **Monitor** page and save immediately.

| Switch | Default | Effect |
|---|---|---|
| Enable monitor | off | The master switch. When off, nothing runs on a schedule — **Run now** still works. |
| Dry-run (safe) / LIVE writes | dry-run | Dry-run finds and searches candidates but writes nothing. |
| Tag only (no search) | off | Only queues new files (stage A below); never searches or sends. |

A good first run: enable the monitor while still in dry-run, press **Run now**, and read the activity log.

## How a pass works

Each pass runs two independent stages that talk to each other through the **processing tag** (`hatate:processing` by default).

**Stage A — intake.** Inbox files with *no tags at all* (known URLs don't count) receive the processing tag. Videos can't be reverse-searched, so they go straight to not-found for the AI tagger instead.

**Stage B — worker.** Every inbox file *carrying* the processing tag is searched and sent — Case 1 tags and URL, Case 2 URL only, or the not-found tag. It then gets its final status tag (found, not found or replaced) and the processing tag is removed.

Because stage B looks for the tag instead of remembering files, nothing gets stranded. Files left in the queue by a crash, a restart or a rate-limited pass are picked up next time, and you can queue any file by hand by adding `hatate:processing` to it in Hydrus.

After the worker, each pass also reconciles [Case 2 duplicates](dashboard.md#case-2-duplicates) and, if enabled, runs the [AI not-found sweep](ai-tagging.md#the-not-found-sweep).

> If no processing tag is set (Settings → Tagging), the monitor falls back to a single stage that searches untagged files directly.

## Schedule

Under **Settings → Automation → Inbox monitor**:

| Setting | Default | |
|---|---|---|
| Run every (minutes) | 15 | Time between passes |
| Max files per pass | 25 | Files the worker — and the AI sweep — handle per pass |

Keep the batch modest. SauceNAO's free tier allows only a limited number of searches a day, and a rate-limited file simply stays queued for a later pass.

## The activity log

The Monitor page shows when the last pass ran, when the next one is due, a one-line summary (queued · searched · found · not found · sent · rate-limited · AI-tagged) and a newest-first log of what each pass did. Individual searches also appear on the [Logs page](troubleshooting.md#logs).
