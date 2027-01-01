# Nunam server

The stack is `compose.yaml` beside this file. Its settings are in `.env`, which is `chmod 600` and holds the passwords; `.env.example` says what each one is for.

| Service | What it is | Reachable at |
| --- | --- | --- |
| `nunam-ui` | the web UI, and the proxy to the API | `UI_HTTPS_PORT` (3443) and `UI_PORT` (3000, http) on the LAN |
| `postgres` | the index: files, text, previews, vectors, accounts | inside the stack only, TLS only |
| `nunam-api` | search, previews, sign-in, and what indexers and the AI worker call; reads pictures and words searched with, with SigLIP on its CPU (about 300 MB more memory once used) | inside the stack only, through `nunam-ui` |
| `nunam-aiworker` | describes images with the providers on the AI page, embeds files with the Ollama server, reads image previews for image search, and finds faces | nowhere; it takes jobs from the API |
| `gotenberg` | converts Office documents to PDF when someone loads a preview (LibreOffice, about 840 MB of image) | the API only, on a network with no way out |
| `migrations` | applies the schema, then exits | nowhere |

Indexers on other machines reach the API through the UI's port, each with its own machine token; nothing else is published.

## Bringing it up the first time

```bash
cd /srv/docker
cp .env.example .env && chmod 600 .env
# Fill in the two passwords, NUNAM_WORKER_TOKEN, NUNAM_SECRETS_KEY, AI_BASE_URL and TZ.
docker compose up -d
docker compose logs nunam-api | grep "setup code"
```

The images come from GitHub Packages (`ghcr.io/devil7dk/nunam-*`). Each [release](https://github.com/Devil7DK/Nunam.AI/releases) is tagged with its version (`0.1.0`, and `0.1` for the newest patch); `latest` and dated tags (`20261124-abc1234`) follow every push to `master`. Each release also attaches `nunam-server-<version>.tar.gz`, this folder with `NUNAM_TAG` set to that version, and the images as `docker load` archives for a server that can't reach ghcr.io.

Open `https://<this machine>:3443`, accept the self-signed certificate, and enter the setup code with a user name and password; that account is the first admin. The code works only while there are no accounts.

The `postgres/` scripts run once, when the data volume is created: `10-roles.sh` makes the API's login from its password in `.env`, and `20-tls.sh` makes the self-signed certificate Postgres requires for TCP logins. Changing those passwords in `.env` later does not change them in the database.

`nunam-ui` creates its own self-signed certificate in `tls/` on first start; the *Add machine* command pins it. To serve your own instead, put `cert.pem` (with intermediates) and `key.pem` there and restart `nunam-ui`. *HTTPS* in the deployment docs covers names, renewals and pinning.

## Adding a machine

Copy the indexer packages (`nunam-indexer-<version>-x64.msi`, `nunam-indexer_<version>_amd64.deb`, `nunam-indexer-<version>-1.x86_64.rpm`, attached to each [release](https://github.com/Devil7DK/Nunam.AI/releases)) into `packages/` beside this file; the newest of each is offered. Then, in the web UI, *Machines* → *Add machine* shows the command to run on the machine. *Adding a machine to the index* in the Nunam docs has the rest.

## Turning on faces

Faces need InsightFace's buffalo_l models, which aren't shipped: their licence allows non-commercial research use only. Download `buffalo_l.zip` from the [InsightFace v0.7 release](https://github.com/deepinsight/insightface/releases/tag/v0.7) and put two of its files in `models/faces/` beside this file:

```sh
mkdir -p models/faces
unzip -j buffalo_l.zip det_10g.onnx w600k_r50.onnx -d models/faces
docker compose restart nunam-aiworker
```

The worker checks their hashes and looks for them again every five minutes. Then turn faces on in the web UI under *AI* → *Faces*, and queue the images already indexed on the **Jobs** page: *Faces* → *Queue the rest*.

## Image search

Searching with a picture, *Similar images* and finding images by words need each image's preview read once by the AI worker; new ones are read as they are indexed. The SigLIP models ship in the images. After updating to a release that adds image search, queue the images already indexed on the **Jobs** page: *Image search* → *Queue the rest*. It runs on the worker's CPU, about 50 ms an image on a desktop processor.

## Updating

```bash
docker compose pull
docker compose up -d
```

`migrations` runs on every `up` and skips what is already applied; the API and AI worker start after it. To stay on one release, set `NUNAM_TAG` to its version (`0.1.0`), or to `0.1` for its patches; a dated tag pins one build of `master`. Copy the same release's indexer packages into `packages/`.

## Looking at it

```bash
docker compose ps
docker compose logs -f nunam-api nunam-aiworker
docker compose exec postgres psql -U nunam -d nunam
```

## Monitoring

`GET /healthz`, on the UI's ports and through any proxy in front of them, answers `{"status":"ok","database":"ok"}` while the API reaches its database, and 503 otherwise. It is open to anyone and tells nothing else. Docker marks `nunam-api` and `nunam-aiworker` unhealthy when theirs stop answering.

For Prometheus, set `NUNAM_METRICS_TOKEN` in `.env`: the API serves `/metrics` on port 9464 and the AI worker on 9465, to requests with `Authorization: Bearer <token>`. Those ports answer nothing else. They listen on the host only until `NUNAM_METRICS_ADDRESS=0.0.0.0` opens them to the LAN. A scrape job:

```yaml
- job_name: nunam
  authorization:
    credentials_file: /etc/prometheus/nunam-token
  static_configs:
    - targets: ['nunam-host:9464', 'nunam-host:9465']
```

The API's numbers cover the whole pipeline, since every indexer and the AI worker send their results through it. Queue and indexer gauges are read from the database at most every 20 seconds, file and table sizes every 5 minutes. Stages are `parse`, `describe`, `embed`, `classify`, `faces` and `image_embed`.

| Metric | What it is |
| --- | --- |
| `nunam_jobs{stage,state}` | Jobs queued, processing, done (kept a week) and failed |
| `nunam_oldest_pending_job_age_seconds{stage,machine}` | How long the longest-waiting job has waited: the sign of a stuck stage |
| `nunam_oldest_processing_job_age_seconds{stage}` | How long ago the oldest job still processing was claimed |
| `nunam_jobs_processed_total{stage,result}` | Results sent: `done`, `failed`, `retry`, `returned` |
| `nunam_job_duration_seconds{stage}` | Claim to done or failed |
| `nunam_indexer_last_seen_timestamp_seconds{machine}` | When the machine's indexer last called in |
| `nunam_indexer_last_scan_finished_timestamp_seconds{machine}` | When it last finished a full scan |
| `nunam_indexer_info{machine,version,state}` | Its version and state (`running`, `scanning`, `paused`) |
| `nunam_files{machine,type}`, `nunam_file_bytes{machine,type}` | Files indexed, and their size |
| `nunam_files_described{machine}`, `nunam_files_embedded{machine}` | Files with a description, and with a text embedding |
| `nunam_db_size_bytes`, `nunam_db_table_rows_estimate{table}`, `nunam_db_table_size_bytes{table}` | The database |
| `nunam_stats_last_refresh_timestamp_seconds{group}`, `nunam_stats_refresh_errors_total{group}` | Whether the database gauges above are current |
| `http_request_duration_seconds{code,method,endpoint}` | API requests by route |
| `nunam_build_info{version}` | The running release |

The AI worker adds what only it sees, the models' answers, with `op` one of `describe`, `embed` and `safety`:

| Metric | What it is |
| --- | --- |
| `nunam_model_request_duration_seconds{op,provider,model}` | Time to a successful answer |
| `nunam_model_request_errors_total{op,provider,model}` | Requests that failed, timed out or came back empty |
| `nunam_model_tokens_total{provider,model,direction}` | Tokens describe providers reported |

Both also serve the usual `process_*` and `system_runtime_*` .NET numbers. Logs are one line per entry, starting `info:`, `warn:`, `fail:` or `crit:`.

## Backing it up

Everything is in the `nunam_pgdata` volume. It can all be rebuilt by indexing again, but descriptions and embeddings take hours of GPU time, so dump it nightly:

```bash
docker compose exec -T postgres pg_dump -U nunam -Fc nunam > backups/nunam-$(date +%F).dump
```
