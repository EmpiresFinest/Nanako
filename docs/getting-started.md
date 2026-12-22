# Getting started

## Installing

Nanako runs as a single Docker container. The image is built automatically and published as `ghcr.io/empiresfinest/nanako:latest`, so there's nothing to compile.

### Unraid

Copy [`deploy/unraid/nanako.xml`](https://github.com/EmpiresFinest/Nanako/blob/main/deploy/unraid/nanako.xml) to `/boot/config/plugins/dockerMan/templates-user/nanako.xml` on your server, then open **Docker → Add Container** and choose the **Nanako** template. It maps the web port and the three volumes for you.

To update later, use the container's **Force update**.

### Docker

```sh
docker run -d --name nanako \
  -p 5099:8080 \
  -v /mnt/user/appdata/nanako/config:/config \
  -v /mnt/user/appdata/nanako/data:/data \
  -v /mnt/user/appdata/nanako/models:/models \
  --restart unless-stopped \
  ghcr.io/empiresfinest/nanako:latest
```

Then open `http://<server-ip>:5099/`.

### Volumes

| Container path | Holds | |
|---|---|---|
| `/config` | `settings.json` (including your Hydrus API key), whitelists and ignored-tag lists | Back this up |
| `/data` | Downloaded thumbnails and matched-URL records | Can be regenerated |
| `/models` | Local AI tagging models | Can grow to several GB |

The container listens on port 8080; the host port (5099 above) is up to you. Nanako has no login, so keep it on your LAN or behind your own reverse proxy.

## Connecting to Hydrus

1. In Hydrus, open **services → manage services → client api**. Make sure the API is running and tick **allow non-local connections** — Nanako connects from a container, not from the Hydrus machine itself.
2. Open **services → review services → client api**, press **add → manually**, name the key (for example *Nanako*) and grant the [permissions below](#api-permissions). Copy the access key.
3. In Nanako, go to **Settings → Connection**. Enter the API host — the Hydrus machine's LAN address and port, e.g. `http://192.168.1.20:45869` — and the access key.
4. Press **Test connection**, choose a **Destination tag service**, and press **Save settings**.

### API permissions

| Permission | Needed for |
|---|---|
| Search for and fetch files | Everything: searches, thumbnails, viewing files |
| Edit file tags | Writing or removing any tags — dashboard, monitor, AI tagging, AI Vision, Browse, hyshare |
| Import and edit URLs | Associating source URLs, and Case 2 sends |
| Import and delete files | Archiving and deleting in Browse and the archive/delete filter |
| Manage file relationships | Flagging Case 2 duplicates |
| Edit file ratings | Favorites in the archive/delete filter, ratings in Browse |
| Edit file notes | Notes in Browse |

Granting every permission is the simplest option for a single-user setup.

### Optional Hydrus services

- A **local tag service named `ai_tags`** — Nanako writes AI tagger and AI Vision tags there by default, away from your curated tags.
- A separate tag service for status tags (for example *downloaded*), if you'd rather keep `nanako:` tags apart; pick it as the *Status-tag service*.

## A safe first run

Both the dashboard and the monitor start in dry-run, so you can watch before anything is written.

1. **Dashboard:** query a handful of files (set **Limit** to 5), press **Start search**, and look through the matches. Sends only report what they would do.
2. When the matches look right, switch the dashboard to **LIVE** and send a couple of files. Check them in Hydrus.
3. **Monitor:** turn on **Enable monitor** while it's still in dry-run, press **Run now**, and read the activity log. When you're happy, switch it to **LIVE writes**.
4. **Optional:** install an AI model (Settings → AI tagging) and turn on the [not-found sweep](ai-tagging.md#the-not-found-sweep).

From there, explore your library in [Browse](browse.md) and clear your inbox with the [archive/delete filter](archive-delete.md) — from your phone, if you like.
