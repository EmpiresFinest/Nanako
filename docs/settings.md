# Settings reference

The **Settings** page holds the options for the main tagging workflow. Changes take effect when you press **Save settings** (at the top or bottom of the page). Everything is stored in `settings.json` in the `/config` volume.

Browse, AI Vision, the archive/delete filter and the Monitor switches are set on their own pages and save automatically — see [settings kept on other pages](#settings-kept-on-other-pages).

## Connection

| Setting | Default | |
|---|---|---|
| API host | — | Your Hydrus client API address including the port, e.g. `http://192.168.1.20:45869`. See [Getting started](getting-started.md#connecting-to-hydrus) |
| API access key | — | The key Hydrus generated for Nanako. **Test connection** checks it and loads the service lists |
| Destination tag service | — | Where booru tags are written (Case 1) |
| Status-tag service | same as destination | Where the `nanako:` status tags are written |
| Associate the source URL with your file | off | On a Case 1 send, adds the matched booru URL to your file's known URLs |

## Search

| Setting | Default | |
|---|---|---|
| Search engine | IQDB | The engine tried first |
| Retry when not found | Don't retry | Don't retry, retry with the same engine, or try the other engine |
| SauceNAO API key | — | Your key from saucenao.com; needed for SauceNAO searches |
| Min. similarity | 80 % | Matches below this count as not found |
| Delay between searches | 60 s | Pause between searches, to respect rate limits |
| Randomize delay | off | Varies each delay by up to ±50 % |
| Parse tags from booru | — | Fetches the tag list from the matched booru post |

### Better image rules

These decide between [Case 1 and Case 2](tags-and-services.md#case-1-and-case-2). A match counts as better only when it wins on at least one rule and loses on none.

| Setting | |
|---|---|
| Preferred file format | A format that counts as an improvement (for example PNG over JPEG) |
| Remote width / height / file size is… | The comparison for each rule, or *(ignored)* |
| File-size tolerance | Size differences within this percentage don't count |

## Sources

Which boorus a match may come from, in order of preference — the top source wins. **Enabled** allows a source and **Get tags** fetches tags from it. Reorder sources with the arrows.

## Tagging

| Setting | Default | |
|---|---|---|
| Which tags to keep | your manual tags, booru tags and Nanako tags | Search-engine tags are off by default |
| Add the rating tag | on | safe / questionable / explicit |
| Add "found" tag | off (`nanako:found`) | |
| Add "not found" tag | off (`nanako:not found`) | |
| Add "tagged" tag | off (`nanako:tagged`) | |
| Add "replaced" tag (Case 2) | on (`nanako:replaced`) | Stamped on your original file |
| Remove the "processing" tag after sending | on (`nanako:processing`) | Applies to dashboard sends — the monitor always clears it. This tag is also the monitor's queue tag |
| Tag whitelist | off | Keep only listed tags: `namespace:*`, `namespace:value` or a bare `value`, one per line. An enabled but empty whitelist keeps nothing |
| Ignored tags | — | Exact tags dropped from every result |
| Old status tags | — | Renames `hatate:` tags left on files in Hydrus. See [Upgrading](tags-and-services.md#upgrading-from-hatate-tags) |

## Automation

| Setting | Default | |
|---|---|---|
| Automatically send results to Hydrus after each manual search | off | Dashboard only, and only while it's LIVE |
| Run every (minutes) | 15 | The [monitor's](monitor.md) interval |
| Max files per pass | 25 | The monitor's batch size (also used by the AI sweep) |
| After a Case 2 re-import, set the original as a duplicate | on | Flags the original and the new copy for Hydrus's duplicate filter |

## AI tagging

See [Local AI tagging](ai-tagging.md) for how these work together.

| Setting | Default | |
|---|---|---|
| Model | the first installed model | The active ONNX model |
| Confidence threshold | 0.35 | 0–1; higher gives fewer tags |
| Write AI tags to | a service named `ai_tags` | |
| Also add a marker tag | off (`ai_tagged`) | |
| Remove the not-found tag when the AI tagger successfully tags a file | off | |
| Enable AI tagging automation | off | Master switch for the not-found sweep |
| Auto-tag files carrying the not-found tag | off | Runs the sweep on every monitor pass |
| AI tag whitelist | on (`character:*`, `series:*`) | |
| AI ignored tags | — | |

## hyshare

Used by [Browse](browse.md#sharing-with-hyshare).

| Setting | Default | |
|---|---|---|
| hyshare base URL | — | The public address of your hyshare instance, without a trailing slash |
| Share tag prefix | `hyshare:` | Must match hyshare's `HYSHARE_SEARCH_PREFIX` |
| Share tag service | — | The tag service hyshare searches (usually *my tags*) |

## Archive/delete

| Setting | Default | |
|---|---|---|
| Quick tags | `reaction:unsorted` on <kbd>PgDn</kbd> | One-key tags for the [archive/delete filter](archive-delete.md#quick-tags). Each has a tag and a key: click the key button, then press the key you want. A key the filter already uses takes on the new meaning (a note says what it replaces); Esc, Enter and Tab can't be used |

## Settings kept on other pages

| Page | Saved automatically |
|---|---|
| [Monitor](monitor.md) | Enable, dry-run, tag only |
| [Browse](browse.md) | Query, services, sort, max results, group namespace, tag-editor service |
| [Archive/delete](archive-delete.md) | Query, file service, sort, max files, grouping, preview size |
| [AI Vision](ai-vision.md) | Server, key, model, prompts and templates, generation options, services, query |
