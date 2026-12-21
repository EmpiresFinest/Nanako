# Browse

Browse is a Hydrus file browser in the spirit of [hydrus-web](https://github.com/floogulinc/hydrus-web): full searches with system predicates, a thumbnail grid, a full-screen viewer, tag editing and [hyshare](https://github.com/floogulinc/hyshare) links. Unlike hydrus-web, it stacks a comic's pages into a single cell. It's separate from the tagging workflow — the only changes it makes to Hydrus are the ones you make.

Everything on the page (query, services, sort, grouping) is remembered automatically.

## Searching

Enter tags separated by commas or new lines. Hydrus's own search syntax passes straight through:

| You type | Finds |
|---|---|
| `character:samus aran` | Files with that tag |
| `character:*` | Files with any tag in a namespace |
| `-meta:wip` | Files without a tag |
| `series:metroid OR series:zelda` | Files with either tag (an OR group inside one entry) |
| `system:inbox`, `system:filesize > 10MB` | System predicates |

The query box autocompletes as you type: matching tags with how many files have each, and the common `system:` predicates once you type `system:`. It works inside `-tag` and `a OR b` too. Pick with <kbd>↓</kbd> / <kbd>↑</kbd> and <kbd>Enter</kbd>, or tap. <kbd>Enter</kbd> with nothing picked searches; <kbd>Shift</kbd>+<kbd>Enter</kbd> starts a new line.

**Open Browse with this query** makes the current query the one that runs when you open the page. Results you've used in the last 30 minutes are kept instead, so coming back from another page, or reloading on a phone, doesn't lose your place.

**Insert system predicate** appends common predicates to the query. If Hydrus can't parse a predicate it answers with HTTP 400, shown as an error above the grid.

| Option | Meaning |
|---|---|
| File service | Which files to search: your files, the trash, a file repository… |
| Tag service | Which tags to match against; all known tags by default |
| Sort by / Order | Any Hydrus sort — import time, size, resolution, duration, views, random, colour… |
| Max | How many results to load (default 2,000). Bigger searches are cut off with a notice |

## Grouping comics and multi-page posts

Hydrus has no "gallery" object; by convention every page of a comic shares one `title:` tag and carries its own `page:` number. Browse follows that convention:

- **Group by namespace** (default `title`) — files with the same value in that namespace become one stack, badged with its file count and title.
- Inside a stack, files are ordered by their numeric `page:` tag (`pages:` works too); pages without a number go last.
- Files without the namespace stay as single cells. Clear the box to turn grouping off.

## The viewer

Click a thumbnail to open it full screen. A stack opens at its first page and <kbd>←</kbd> / <kbd>→</kbd> step through the stack; a single file steps through the whole result list. <kbd>Esc</kbd> closes the viewer.

The side panel shows dimensions, size, type, duration, import and modified times, and every tag grouped by tag service — click a tag to add it to your search. It also has **Archive** / **Back to inbox**, **Edit tags**, **Open raw** (the original file in a new tab) and **Copy hyshare link**.

Videos stream straight from Hydrus and can be seeked.

## Selecting and the right-click menu

Tick the checkbox on a cell to select it (a stack selects all of its files). **Select page** selects every cell on the current grid page.

Right-click a cell for:

| Item | What it does |
|---|---|
| View | Opens the viewer |
| Select / Deselect | Toggles the selection |
| Manage tags… | Opens the tag editor for the file, or the whole stack |
| Archive / Back to inbox | Applies to every file in the cell |
| Copy hyshare link | Single files, when hyshare is configured |
| Open raw | Opens the original file in a new tab |

## Managing tags

Open the tag editor from the right-click menu, from the selection bar (**Manage tags** for every selected file), or from the viewer (**Edit tags**).

- **Add:** type tags separated by commas, pick the tag service to write to, and press **Add** or <kbd>Enter</kbd>.
- **Remove:** click **✕** on a tag. It's removed from every *local* tag service that holds it; tags from a tag repository need a petition in Hydrus and are left alone.
- With several files open, a tag that's on only some of them shows a count such as `×3`.

Changes reload the affected files from Hydrus right away, so editing a `title:` tag regroups the grid immediately.

## Sharing with hyshare

[hyshare](https://github.com/floogulinc/hyshare) publishes Hydrus files as web galleries. Configure it once under **Settings → hyshare** (base URL, share-tag prefix and tag service), then:

- **Copy hyshare link** copies a single file's `…/view/{hash}` address.
- With files selected, enter a gallery name and press **Share via hyshare**. Every selected file is tagged `hyshare:<name>` and you get the `…/gallery/<name>` link.

## Triaging results

**Archive/delete filter** above the grid opens the [archive/delete filter](archive-delete.md) on the current results — or on just the selected files, if any are selected.
