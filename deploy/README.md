# Deploying Nanako (Docker / Unraid)

Nanako ships as a single Linux container. **You don't build it** — GitHub
Actions builds the `linux/amd64` image on every push to `main` and publishes it
to the GitHub Container Registry (GHCR) at:

```
ghcr.io/empiresfinest/nanako:latest
```

Unraid (or any Docker host) just pulls it. Nothing to install on the server or
your PC.

> **One-time setup:** the GHCR package must be reachable by your server.
> - **Public package (simplest):** on GitHub → your profile → **Packages** →
>   `nanako` → **Package settings** → **Change visibility → Public**. The image
>   holds no secrets (your Hydrus key lives in the mounted `/config` volume, not
>   the image), so public is safe. Then Unraid pulls with no credentials.
> - **Private package:** create a GitHub Personal Access Token with
>   `read:packages` and add it under Unraid **Settings → Docker → Registry**
>   (or `docker login ghcr.io`).

## 1. Run it

### Unraid template (recommended)

Copy [`unraid/nanako.xml`](unraid/nanako.xml) to
`/boot/config/plugins/dockerMan/templates-user/nanako.xml` on the server, then
**Docker → Add Container → Template: Nanako**. It points at the GHCR image and
maps the three volumes and the web port for you. To grab a newer build later,
use the container's **Force update**.

### Quick `docker run`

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

### Building it yourself (optional)

You never need to, but the `Dockerfile` at the repo root works with a plain
`docker build -t nanako:latest .` on any Docker host.

## 3. Volumes

| Container path | Holds | Notes |
|---|---|---|
| `/config` | `settings.json` (**your Hydrus API key lives here**), tag whitelist/ignoreds, thumbnails cache | Back this up. |
| `/data` | downloaded thumbnails, matched-URL records | Regenerable. |
| `/models` | local AI tagging models | Each model is a folder (`info.json` + `model.onnx`/`.ort` + `selected_tags.csv`). Can be several GB — a dedicated share is a good idea. |

The container listens on **8080** internally; the host port (default **5099**)
is up to you. Environment variables `NANAKO_CONFIG_DIR`, `NANAKO_DATA_DIR`,
`NANAKO_MODELS_DIR` are baked to `/config`, `/data`, `/models` — no need to set
them.

## 4. First run

1. Open the web UI and go to **Settings → Connection**. Enter your Hydrus
   Client API host (e.g. `http://192.168.x.x:45869`) and access key, then
   **Test**.
2. (Optional) **Settings → AI tagging → Model manager**: download a model, or
   drop a model folder into the `/models` volume and press **Rescan**.
3. The **Monitor** starts in dry-run; watch a pass before enabling live writes.

## Notes

- **Existing installs (formerly "Hanate"):** your running container and its
  `/mnt/user/appdata/hanate/*` volumes keep working — just point the container
  at the new image name (`ghcr.io/empiresfinest/nanako:latest`) and keep your
  existing volume mappings. Settings are converted on first start; the dashboard
  then offers to rename the old status tags in Hydrus.
- **No GPU required.** Inference runs on CPU (a few seconds per image) — fine for
  a not-found failover.
- The AI tagger loads `.ort` and `.onnx` models in the Hydrui packaging, so the
  [Hydrui model releases](https://github.com/hydrui/hydrui/releases/tag/models)
  work as-is.
- Single-user tool with no auth — keep it on your LAN / behind your own reverse
  proxy if you expose it.
