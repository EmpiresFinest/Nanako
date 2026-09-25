# Logs and troubleshooting

## Logs

The **Logs** page has two tabs. Both keep entries in memory, newest first, and are cleared when the container restarts.

- **Search** — one line per image search from the dashboard and the monitor: engine, outcome (*Found*, *Not found*, *Rate limited*, *Error* or *Skipped*), details and the file. The last 500 are kept.
- **AI Vision** — the full raw model answer for every analysis, with the model, time taken, any error and a *truncated* badge. The last 200 are kept.

The [Monitor page](monitor.md#the-activity-log) has its own activity log describing each pass.

## Common problems

### Hydrus shows as Unreachable

- The API host must be reachable **from the container**. Use the Hydrus machine's LAN address and port (45869 by default), not `localhost`.
- In Hydrus, the client API must be running and set to allow non-local connections (*services → manage services → client api*).
- Check the access key, then press **Test connection** on Settings → Connection.

### An action fails with a permissions message

Each feature needs its own API permission — see [API permissions](getting-started.md#api-permissions). The usual culprits are **Edit file tags** for any tag change, **Import and delete files** for archiving and deleting, and **Import and edit URLs** for Case 2 sends.

### Nothing gets written

- The dashboard's switch must read **LIVE — writes to Hydrus**.
- The monitor must be enabled *and* switched off dry-run.
- Changes on the Settings page need **Save settings**.

### Lots of "Rate limited"

SauceNAO and IQDB limit how often you can search. Raise *Delay between searches*, lower the monitor's *Max files per pass*, or add a SauceNAO API key. Rate-limited files stay queued and are retried on a later monitor pass, or with **Retry** on the dashboard.

### A tag won't go away

Tags can only be removed from **local** tag services. A tag that comes from a tag repository needs a petition in Hydrus.

### AI Vision responses are cut off

Reasoning models spend hidden "thinking" tokens out of the same *Max tokens* budget as the answer. When a response stops mid-sentence and loses its `TAGS:` line, the file shows **cut off at max tokens**. Raise *Max tokens* (2000 or more) or set *Reasoning effort* to *low*. If the budget ran out before any answer at all, the error says so.

### AI Vision can't connect

Use the LAN address of the machine running the model — inside Docker, `localhost` means the container itself. In LM Studio, start the server from the Developer tab. Press **↻** next to the model list to test.

### The AI tagger writes nothing

Install a model (Settings → AI tagging → Model manager) and check the AI whitelist: by default only `character:` and `series:` tags are kept, so many images produce nothing. Lower the confidence threshold for more tags.

### "Copy failed" when copying a link

On plain-HTTP addresses Nanako falls back to an older copy method. If your browser blocks that too, the link is shown next to the message so you can copy it by hand.

### "Reconnecting…" appears, especially on a phone

The browser lost its live connection to Nanako — normal when a phone locks its screen. It reconnects by itself; if the server no longer has the old session, the page reloads. Anything held on the server — Browse results, AI Vision files, archive/delete sessions — is still there afterwards.

### Nanako is using a lot of memory

Look at the **Memory** card on the [Dashboard](dashboard.md#memory). Normal use is a few hundred MB, plus the size of the local AI model while one is loaded. The model unloads itself after 10 minutes idle; **Free memory** unloads it at once.

Only one AI model is kept in memory at a time, so switching models doesn't add up. To put a hard ceiling on the container, set a memory limit in its Unraid settings (Advanced view → *Extra Parameters*, e.g. `--memory=2g`), and .NET collects more eagerly to stay under it. Allow at least 1 GB more than your AI model's size.

### A new feature or doc change doesn't appear

Pull the latest image and recreate the container. On Unraid, use the container's **Force update**.
