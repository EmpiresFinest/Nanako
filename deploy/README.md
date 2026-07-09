# Deploying Hanate (Docker / Unraid)

Hanate ships as a single Linux container. Docker isn't installed on the dev
machine, so the image is built **on the Unraid server** (or any Docker host).

## 1. Build the image

From the repo root (where the `Dockerfile` is):

```sh
docker build -t hanate:latest .
```

This produces a `linux/amd64` image (~250 MB) with the .NET 8 runtime, the app,
and the OpenMP library the ONNX Runtime needs.

## 2. Run it

### Quick `docker run`

```sh
docker run -d --name hanate \
  -p 5099:8080 \
  -v /mnt/user/appdata/hanate/config:/config \
  -v /mnt/user/appdata/hanate/data:/data \
  -v /mnt/user/appdata/hanate/models:/models \
  --restart unless-stopped \
  hanate:latest
```

Then open `http://<server-ip>:5099/`.

### Unraid template

Copy [`unraid/hanate.xml`](unraid/hanate.xml) to
`/boot/config/plugins/dockerMan/templates-user/hanate.xml` on the server, then
**Docker → Add Container → Template: Hanate**. It maps the three volumes and the
web port for you. (The template references the locally-built `hanate:latest`, so
build step 1 first.)

## 3. Volumes

| Container path | Holds | Notes |
|---|---|---|
| `/config` | `settings.json` (**your Hydrus API key lives here**), tag whitelist/ignoreds, thumbnails cache | Back this up. |
| `/data` | downloaded thumbnails, matched-URL records | Regenerable. |
| `/models` | local AI tagging models | Each model is a folder (`info.json` + `model.onnx`/`.ort` + `selected_tags.csv`). Can be several GB — a dedicated share is a good idea. |

The container listens on **8080** internally; the host port (default **5099**)
is up to you. Environment variables `HATATE_CONFIG_DIR`, `HATATE_DATA_DIR`,
`HATATE_MODELS_DIR` are baked to `/config`, `/data`, `/models` — no need to set
them.

## 4. First run

1. Open the web UI and go to **Settings → Connection**. Enter your Hydrus
   Client API host (e.g. `http://192.168.x.x:45869`) and access key, then
   **Test**.
2. (Optional) **Settings → AI tagging → Model manager**: download a model, or
   drop a model folder into the `/models` volume and press **Rescan**.
3. The **Monitor** starts in dry-run; watch a pass before enabling live writes.

## Notes

- **No GPU required.** Inference runs on CPU (a few seconds per image) — fine for
  a not-found failover.
- The AI tagger loads `.ort` and `.onnx` models in the Hydrui packaging, so the
  [Hydrui model releases](https://github.com/hydrui/hydrui/releases/tag/models)
  work as-is.
- Single-user tool with no auth — keep it on your LAN / behind your own reverse
  proxy if you expose it.
