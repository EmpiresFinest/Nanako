# Local AI tagging

When SauceNAO and IQDB find nothing, Nanako can tag a file with a local **ONNX autotagger** — the same kind of model booru sites use to suggest tags. It runs inside the container; no internet service is involved.

By default it only keeps `character:` and `series:` tags, and it writes them to a **separate tag service** so AI guesses never mix with curated tags.

## Installing a model

Settings → **AI tagging** → **Model manager**:

- **Download a model:** paste the URL of a Hydrui-format `.zip` (see the [Hydrui model releases](https://github.com/hydrui/hydrui/releases/tag/models)) and press **Download**. Large models are around 1 GB, and the download continues if you leave the page.
- Or copy a model folder (`info.json`, `model.onnx` or `model.ort`, and `selected_tags.csv`) into the `/models` volume and press **Rescan**.
- **Delete** removes an installed model.

Choose the active model under **Model** and set the **Confidence threshold** (0–1, default 0.35). A higher threshold gives fewer, safer tags.

A model is loaded into memory the first time it's used and unloaded again after 10 minutes idle, and only one is held at a time — see [Nanako is using a lot of memory](troubleshooting.md#nanako-is-using-a-lot-of-memory).

## Where the tags go

| Setting | Default | |
|---|---|---|
| Write AI tags to | a service named `ai_tags` | Create a local tag service called *ai_tags* in Hydrus, or pick any other service |
| Also add a marker tag | off (`ai_tagged`) | Stamps every AI-tagged file so they're easy to find |
| Remove the not-found tag when the AI tagger successfully tags a file | off | Clears `hatate:not found` from files the model identified |

The not-found removal only happens when at least one real tag was written. If nothing the model predicts passes the whitelist, the file keeps its not-found tag. The tag is removed from every local tag service holding it, the same way the processing tag is cleared.

## Whitelist and ignored tags

The AI tagger has its own lists, separate from the booru ones:

- **AI tag whitelist** (on by default) — one entry per line: `namespace:*` keeps a whole namespace, `namespace:value` keeps one exact tag, and a bare `value` keeps an unnamespaced tag. The default list is `character:*` and `series:*`.
- **AI ignored tags** — exact tags that are never written.

Edits apply to the next prediction.

## Tagging by hand

On the [dashboard](dashboard.md), each result has a **Local AI tagging** card: **Predict AI tags**, remove any you disagree with, then **Send to ai_tags**. The toolbar's **AI-tag** and **Send AI tags** buttons do the same for every file in scope. Sending respects the dashboard's dry-run/LIVE switch.

Still images are tagged from the full-resolution file; videos from Hydrus's thumbnail frame.

## The not-found sweep

Settings → AI tagging → **Automation**:

- turn on **Enable AI tagging automation**, and
- turn on **Auto-tag files carrying the "hatate:not found" tag**.

With both on, every [monitor](monitor.md) pass also AI-tags files that have the not-found tag but not the marker tag, up to the monitor's batch size. Because it looks for the *tag*, it covers your existing backlog and anything you tag `hatate:not found` by hand in Hydrus — not just files that became not-found during that pass.

Every swept file receives the marker tag (`ai_tagged`) even when the model finds nothing, so no file is processed twice. Rate-limited searches never trigger the sweep, since a booru match may still turn up later. The sweep follows the monitor's dry-run switch.
