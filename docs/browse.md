# Browse

Browse is a Hydrus file browser in the spirit of [hydrus-web](https://github.com/floogulinc/hydrus-web): full searches with system predicates, a thumbnail grid, a full-screen viewer, tag editing and [hyshare](https://github.com/floogulinc/hyshare) links. Unlike hydrus-web, it stacks a comic's pages into a single cell. It's separate from the tagging workflow — the only changes it makes to Hydrus are the ones you make.

Everything on the page (query, services, sort, grouping, saved searches) is remembered automatically.

## Searching

Type a tag and pick it from the suggestions, which show how many files have each. It becomes a chip and the results update straight away. Hydrus's own search syntax works:

| You type | Finds |
|---|---|
| `character:samus aran` | Files with that tag |
| `character:*` | Files with any tag in a namespace |
| `-meta:wip` | Files without a tag |
| `series:metroid OR series:zelda` | Files with either tag (one chip) |
| `system:inbox`, `system:filesize > 10MB` | System predicates — type `system:` to see the common ones |

- **Finish a tag** with a comma or <kbd>Enter</kbd>, or pick a suggestion with a tap, <kbd>↓</kbd> and <kbd>Enter</kbd>, or <kbd>Tab</kbd>.
- **Change one** by tapping the chip: it goes back into the box. <kbd>Backspace</kbd> in an empty box does the same to the last chip.
- **Drop one** with its ✕. The search runs again, unless that was the last chip.
- An empty search finds everything.

**＋** adds a filter without typing: file type, date, size, resolution, shape, duration, number of tags, rating, website and more. Tap a file-type chip to change its choices.

If Hydrus can't parse a predicate it answers with HTTP 400, shown as an error above the grid.

The options sit under the search bar, or behind **⚙** on a phone:

| Option | Meaning |
|---|---|
| Sort by / Order | Any Hydrus sort — import time, size, resolution, duration, views, random, colour… |
| File service | Which files to search: your files, the trash, a file repository… |
| Tag service | Which tags to match against; all known tags by default |
| Group by namespace | See [comics](#grouping-comics-and-multi-page-posts) |
| Images per row / Thumbnail size | The size of the grid; phones and wide screens each have their own |
| Load at a time | How many files to load in one go (default 2,000). A bigger search ends with a **Load more** button |

## Saved searches

Press **★** to save the current search under a name. It keeps the sort order and services too. Saved searches appear as buttons above the results; saving again under the same name replaces the old one.

In the same menu, **Open Browse with the current query** makes it the search that runs when you open the page. Results you've used in the last 30 minutes are kept instead, so coming back from another page, or reloading on a phone, doesn't lose your place.

## Grouping comics and multi-page posts

Hydrus has no "gallery" object; by convention every page of a comic shares one `title:` tag and carries its own `page:` number. Browse follows that convention:

- **Group by namespace** (default `title`) — files with the same value in that namespace become one stack, badged with its file count and title.
- Inside a stack, files are ordered by their numeric `page:` tag (`pages:` works too); pages without a number go last.
- Files without the namespace stay as single cells. Clear the box to turn grouping off.

## The viewer

Tap a thumbnail to open it. A stack steps through its own pages; a single file steps through all the results. More thumbnails load as you scroll, and closing the viewer takes you to the last image you looked at.

| | Touch | Mouse and keyboard |
|---|---|---|
| Next / previous | Swipe left / right | <kbd>→</kbd> / <kbd>←</kbd>, or the arrows at the sides |
| Close | Swipe down, or the phone's back button | <kbd>Esc</kbd>, or click beside the image |
| Zoom | Pinch, or double-tap | Scroll wheel, or double-click; drag to move |
| Info and tags | Swipe up, or ⓘ | <kbd>I</kbd> |
| Hide the buttons | Tap the image | — |
| Full screen | ⛶ | <kbd>F</kbd> |

**Archive** (or **To inbox**), **Tags**, **Copy link** and **Delete** are at the bottom on a phone, and in the side panel on a wide screen. Tap a tag in the info panel to add it to your search.

**⬇** saves the original file. **➦** hands it to your phone's share sheet, and appears only when Nanako is opened over `https://`.

The info panel shows where a file came from, its ratings, notes and tags. Saving ratings needs the Hydrus API permission **edit file ratings**, and notes need **edit file notes**.

Large images are shown in a smaller version where the screen can't tell the difference, and switch to the original when you zoom in. Videos stream from Hydrus and can be seeked.

## Selecting files

**Touch:** press and hold a thumbnail, then tap others to add them. **Mouse:** tick the box that appears on a thumbnail. A stack selects all of its files, and **Select all** takes everything loaded so far.

The bar at the bottom then offers **Archive** (or **To inbox**), **Tags**, **Share**, **Triage** and **Delete**. Press ✕ to clear the selection.

With a mouse, right-clicking a thumbnail offers the same actions for that file or stack.

## Deleting

**Delete** moves files to the Hydrus trash and asks first when there's more than one. **Undo** is offered for ten seconds. After that you can still get them back: search with **File service** set to the trash and choose **Restore**. Files already in the trash are never deleted again from here.

## Managing tags

Open the tag editor from the viewer (**Tags**), from the selection bar for every selected file, or from the right-click menu.

- **Add:** type tags separated by commas, with the same suggestions as the search box, pick the tag service to write to, and press **Add** or <kbd>Enter</kbd>.
- **Remove:** click **✕** on a tag. It's removed from every *local* tag service that holds it; tags from a tag repository need a petition in Hydrus and are left alone.
- With several files open, a tag that's on only some of them shows a count such as `×3`.

Changes reload the affected files from Hydrus right away, so editing a `title:` tag regroups the grid immediately.

## Sharing with hyshare

[hyshare](https://github.com/floogulinc/hyshare) publishes Hydrus files as web galleries. Configure it once under **Settings → hyshare** (base URL, share-tag prefix and tag service), then:

- **Copy hyshare link** copies a single file's `…/view/{hash}` address.
- With files selected, press **Share**, enter a gallery name and press **Share** again. Every selected file is tagged `hyshare:<name>` and you get the `…/gallery/<name>` link.

## Triaging results

**Archive/delete filter** (**Triage** on a phone) above the grid opens the [archive/delete filter](archive-delete.md) on the current results — or on just the selected files, if any are selected.

## On a phone

Browse is built to be used one-handed: thumbnails run edge to edge, the search bar stays at the top, and the actions are at the bottom.

### Installing it as an app

Browsers only install sites opened over `https://`. Then **Install app** appears in Nanako's menu (or use the browser's **Install app** / **Add to Home screen**), and it opens without the address bar.

- **You already use a reverse proxy** (for hydrus-web, say): add Nanako to it. It needs WebSockets allowed.
- **Tailscale:** its *Serve* feature gives the container an `https://` address on your private network.
- **No server changes:** in Chrome or Brave, open `chrome://flags/#unsafely-treat-insecure-origin-as-secure` (`brave://` in Brave), enter Nanako's address such as `http://192.168.1.20:5099`, enable it and restart the browser.

Nanako has no login, so keep it on your home network or VPN rather than the open internet.
