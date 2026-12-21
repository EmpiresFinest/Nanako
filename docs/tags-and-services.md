# Tags and services

Nanako writes to up to three kinds of tag service in Hydrus, and uses a few `nanako:` tags to track where each file is in the workflow.

## Tag services

| Service | Set on | Receives |
|---|---|---|
| Destination tag service | Settings → Connection | Booru tags from a match (Case 1), your own tags, the rating |
| Status-tag service | Settings → Connection | The status tags below. Leave it on *same as destination* to keep everything together, or point it at a separate service such as *downloaded* |
| AI tag service | Settings → AI tagging | The local AI tagger's tags and its marker tag. Defaults to a service named `ai_tags` |

Other tools choose their own service: AI Vision writes to the AI tag service unless you pick another, Browse's tag editor writes to whichever service you select, and hyshare share tags go to the service set under Settings → hyshare.

## Case 1 and Case 2

When a search finds a match, Nanako compares the remote image with your copy using the "better image" rules (Settings → Search):

- **Case 1 — your copy is as good or better.** The booru tags go onto your existing file and, with *Associate the source URL* on, the booru URL is added to its known URLs. Nothing is downloaded.
- **Case 2 — the remote image is better.** Nanako sends only the URL to Hydrus, which downloads the better copy as a new file and tags it with its own downloader. Your original gets `nanako:replaced`, and the two can be flagged as potential duplicates so Hydrus's duplicate filter lets you keep the better one.

A remote image counts as better only when it wins on at least one enabled rule (width, height, file size, preferred format) and loses on none. The file-size tolerance stops a marginally bigger re-encode from counting as better.

## Status tags

| Tag | Added when | Removed when |
|---|---|---|
| `nanako:processing` | The monitor queues an untagged inbox file, or you add it by hand | The file reaches a final status — always by the monitor, and on dashboard sends when *Remove the "processing" tag after sending* is on |
| `nanako:found` | A Case 1 match is sent (with *Add "found" tag* on) | — |
| `nanako:not found` | No match was found (with *Add "not found" tag* on) | The local AI tagger identifies the file (with that option on) |
| `nanako:replaced` | A Case 2 send replaces your original (on by default) | — |
| `nanako:tagged` | Tags are sent to a file (with *Add "tagged" tag* on) | — |
| `ai_tagged` | The AI tagger processes the file; AI Vision can add it too | — |

Every one of these tag names can be changed under Settings → Tagging and Settings → AI tagging.

### Upgrading from `hatate:` tags

Before December 2026 these tags started with `hatate:`. When you first start a newer version:

1. **Your settings are converted automatically** — tag names, saved searches and whitelists. The originals are kept next to them as `*.before-rename`.
2. **Tags on files in Hydrus need one click.** The dashboard shows a notice: press **Check Hydrus**, then **Rename tags**. Each file keeps its tag in the same tag service, only the prefix changes. Until you do, files still tagged `hatate:processing` aren't picked up by the monitor.

If something outside Nanako adds the old tag — a phone shortcut, an import folder, Hydrus Companion — change it there too. You can run the rename again at any time under Settings → Tagging → **Old status tags**.

## A file's typical journey

1. It's imported into the inbox with no tags.
2. The monitor adds `nanako:processing`.
3. It's searched:
   - found → tags (and the URL) are written and it gets `nanako:found`, or for Case 2 the better copy is downloaded and the original gets `nanako:replaced`;
   - not found → it gets `nanako:not found`.
4. `nanako:processing` is removed.
5. If it wasn't found, the AI sweep adds character and series tags to `ai_tags`, stamps `ai_tagged`, and can clear `nanako:not found`.
6. You archive or delete it in the [archive/delete filter](archive-delete.md).

## Local and repository services

Tags can only be removed from **local** tag services. A tag that comes from a tag repository (such as the PTR) can't be deleted directly — Hydrus requires a petition — so Nanako leaves those alone.
