# Nanako

A Dockerized, web-based reimagining of [hatate-iqdb-tagger](https://github.com/nostrenz/hatate-iqdb-tagger) for self-hosting (e.g. on Unraid), fronted by Nanako, the project mascot.

<p align="center">
  <img src="assets/chibinanakofixcrop.png" alt="Nanako, the project mascot" width="220" />
</p>

> Note: the internal .NET namespace and project names (`Hatate.Core`, `Hatate.Web`) still carry the original name; only the product/repo is branded **Nanako** (formerly Hanate).

It queries a [Hydrus](https://hydrusnetwork.github.io/hydrus/) instance for images (by tag, e.g. `hatate:processing`), looks them up on **SauceNAO** and **IQDB**, lets you review matches in the browser, and writes tags / source URLs back to Hydrus.

## Why this exists

The original is a Windows-only **WPF / .NET Framework 4.8** desktop app. This project keeps the valuable domain logic — the Hydrus API client, the SauceNAO/IQDB search engines, and the booru parsers — and migrates it to **.NET 8** behind an **ASP.NET Core + Blazor Server** web UI, so it can run headless in a Linux container while preserving the interactive match-review workflow.

## Solution layout

| Project | Purpose |
|---|---|
| `src/Hatate.Core` | Ported domain logic: models, Hydrus API client, SauceNAO/IQDB engines, booru parsers, the search/comparison orchestration. No UI dependencies. |
| `src/Hatate.Web` | Blazor Server web app: the review UI, settings pages, background worker, and REST/SignalR surface. |

## Build

Requires the **.NET 8 SDK**.

```sh
dotnet build Nanako.sln
dotnet run --project src/Hatate.Web
```

## Documentation

The user guide lives in [`docs/`](docs/index.md) — start at the [contents page](docs/index.md).
The same pages are built into the app under **Help** (and the **?** next to each page title).

## Status

Functional and in daily use: query + review + write-back to Hydrus, a background inbox
monitor, local AI tagging (ONNX autotaggers) as a not-found failover, a Hydrus file browser
with comic grouping and hyshare links, a phone-friendly archive/delete filter, and an
LLM-backed AI Vision tab. Ships as a Docker image (`ghcr.io/empiresfinest/nanako:latest`)
with an Unraid template in [`deploy/`](deploy/).

## Workflow (target behaviour)

1. Query Hydrus for images matching a tag set; pull their thumbnails.
2. Search each on SauceNAO / IQDB; classify as same image vs. a better/worse version existing elsewhere.
3. Review ambiguous matches in the browser (the matcher misidentifies often, so manual correction is first-class).
4. Write back to Hydrus:
   - **Our copy is as-good-or-better** → add tags + associate the source URL to the existing file (never re-import locally).
   - **A better version exists** → send the URL only, so Hydrus re-downloads it and imports tags via its own logic.

Local-disk image loading from the original app is intentionally dropped — Hydrus is the only input source.
