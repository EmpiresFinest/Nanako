# Nanako documentation

Nanako is a self-hosted web app that works alongside your [Hydrus](https://hydrusnetwork.github.io/hydrus/) client. It finds sources for untagged images on SauceNAO and IQDB, writes tags and source URLs back to Hydrus, falls back to a local AI tagger when no source exists, and adds browser-based tools Hydrus doesn't have: a file browser that understands comics, a phone-friendly archive/delete filter, and an LLM-powered vision tab.

These pages are also built into the app — open **Help** in the sidebar, or click the **?** next to any page title.

## Contents

| Page | What it covers |
|---|---|
| [Getting started](getting-started.md) | Installing the container, connecting Hydrus, API permissions, a safe first run |
| [Dashboard](dashboard.md) | The manual workflow: query Hydrus, search, review matches, send tags back |
| [Inbox monitor](monitor.md) | Background automation that queues, searches and tags new inbox files |
| [Browse](browse.md) | Searching and viewing files, title/page grouping, tag editing, hyshare links |
| [Archive/delete filter](archive-delete.md) | Swipe through your inbox from a phone or a desktop, keeping or trashing files |
| [Local AI tagging](ai-tagging.md) | ONNX autotagger models, the AI whitelist, the not-found sweep |
| [AI Vision](ai-vision.md) | Sending images to an LLM (LM Studio, OpenRouter…) for descriptions and tags |
| [Tags and services](tags-and-services.md) | Which tag service receives what, Case 1 vs Case 2, and the status tags |
| [Settings reference](settings.md) | Every option on the Settings page, tab by tab |
| [Logs and troubleshooting](troubleshooting.md) | The Logs page and fixes for common problems |

## How the pieces fit together

1. A file arrives in your Hydrus **inbox** with no tags.
2. The [monitor](monitor.md) — or you, on the [dashboard](dashboard.md) — looks it up on SauceNAO or IQDB.
3. **Found:** booru tags and the source URL are written to your file, or a better copy is sent to Hydrus to download (see [Case 1 and Case 2](tags-and-services.md#case-1-and-case-2)).
4. **Not found:** the file is tagged `hatate:not found`, and the [local AI tagger](ai-tagging.md) can add characters and series.
5. You work through the results in the [archive/delete filter](archive-delete.md) or explore them in [Browse](browse.md).

## Quick answers

- **Nothing is being written to Hydrus.** Both the dashboard and the monitor start in dry-run and have to be switched to LIVE. See [a safe first run](getting-started.md#a-safe-first-run).
- **Which settings save by themselves?** Browse, AI Vision, the archive/delete filter and the Monitor switches save as you change them. The Settings page needs **Save settings**.
- **Can Nanako delete my files?** Only the archive/delete filter deletes, only after you press **Commit**, and only into the Hydrus trash, where files can be restored.
