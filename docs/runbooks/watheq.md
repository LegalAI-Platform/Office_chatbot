# Watheq on Hazem's server

Since 2026-12-15, Watheq, the office's case system, runs on the same server as Hazem. The owner approved it on
that day, with a ceiling for each system so that neither crowds the other. Watheq is its own compose project,
`watheq`, in `~/watheq` (the `office` user's home). Its runbook is Watheq's own `platform/DEPLOY.md`, in the
section «Beside Hazem on one server».

## How they share the server

| | Hazem | Watheq |
|---|---|---|
| Address | hazem-office.tech, panel., chat. | watheq.hazem-office.tech |
| Way in | Cloudflare tunnel → edge | Cloudflare tunnel → Hazem's edge → `watheq-nginx` (over `watheq_link`) |
| Public ports | none | none (127.0.0.1:8090, for its own checks) |
| CPU priority | normal (1024) | low (`cpu_shares: 256`); each service has a cap |
| Out of memory | protected | stopped first (`oom_score_adj: 300`) |
| Nightly backup | 03:00 | 02:30 (`watheq.sh install-timers`) |

`watheq_link` is created by Hazem's compose and is internal: it has no way out. Only three containers are on it:
Hazem's edge, Hazem's api and Watheq's nginx. Watheq's backend, database and documents stay on Watheq's own network.
The edge answers 404 to `/api/integrations/` from the internet: Hazem's door into Watheq is for the api only.

## Ceilings (2026-12-15)

The peaks are from the server's first 15 days, 2026-11-30 to 2026-12-15. The whole of Hazem peaked at 3.5 GB of
7.75 GB, and its CPU at 62% of the 2 cores.

**Hazem** (`docker-compose.yml`):

| Service | Peak | Memory | CPU |
|---|---|---|---|
| n8n | 916 MB | 1.5 GB | 1.5 |
| chatwoot-sidekiq | 610 MB | 1 GB | 1 |
| chatwoot | 446 MB | 1 GB | 1.5 |
| api | 309 MB | 1 GB | 1.5 |
| postgres | 229 MB | 1 GB | 1.5 |
| chatwoot-db | 142 MB | 512 MB | 1 |
| tunnel-named | 53 MB | 256 MB | 0.5 |
| garage | 50 MB | 256 MB | 1 |
| chatwoot-redis | 24 MB | 256 MB | 0.5 |
| redis | 8 MB | 384 MB | 0.5 |

The monitoring had its ceilings already (v1.107).

**Watheq** (its `platform/docker-compose.beside-hazem.yml`), about 3.1 GB in all:

| Service | Memory | CPU |
|---|---|---|
| backend (2 web workers) | 1 GB | 1 |
| celery (1 worker process) | 768 MB | 0.5 |
| db | 512 MB | 0.75 |
| minio | 384 MB | 0.5 |
| redis | 320 MB | 0.25 |
| nginx | 64 MB | 0.5 |
| frontend | 64 MB | 0.25 |

OCR is off (`OCR_ENABLED=false`, the owner on 2026-12-15: «وقف الـ OCR»). Scans are kept and shown, but they are
not read.

To see where they stand: `docker stats --no-stream`, or Grafana's «Hazem · Resources: Hazem & Watheq» (below).

## In Grafana

Since 2026-12-15, Hazem's monitoring watches Watheq too. Grafana is on `127.0.0.1:3300`, through an SSH tunnel.
- **Metrics:** Telegraf reads Watheq's containers as well as Hazem's. Prometheus labels each container with
  `system` (`hazem` or `watheq`), because both systems have a `redis`.
- **Hazem · Resources: Hazem & Watheq:**
  - what each system takes of the CPU and the memory, now and over time, against its ceilings;
  - a table of averages and peaks over the time range you pick (7 or 30 days to compare);
  - Watheq's containers one by one;
  - every container of both, biggest first.
- **Hazem · Server & Containers:** Hazem's containers only. Samples from before the label existed count as Hazem's.
- **Hazem · Logs:** Watheq's lines too. Use the System selector. They pass the same masks before Loki keeps them.
- **Alerts** (`infra/monitoring/prometheus/rules/watheq.yml`), all warnings:
  - `WatheqDown`: `/api/health/ready` through its nginx.
  - `WatheqPublicDown`: `https://watheq.hazem-office.tech/` from outside.
  - `WatheqContainerExited`.
  - The container alerts (unhealthy, restarting, near its memory limit) name the system too.
  - On a machine without Watheq, none of these fire.

## Hazem ↔ Watheq

Hazem's `.env` has:
- `WATHEQ_BASE_URL=http://watheq-nginx/api/integrations/hazem`;
- `WATHEQ_API_KEY`, the same value as Watheq's `HAZEM_API_KEY`. It was made on the server, and nobody has seen it.

The case question still runs only once `hazem.case_status` is on (DECISIONS v1.121).

## Day to day

- **Start order after a reboot:** Docker restarts both systems. Watheq's nginx waits for `watheq_link`, which only
  Hazem's compose creates. If Watheq's nginx is down, run `cd ~/watheq/platform && ./watheq.sh start`.
- **Upgrading Watheq:** never run `watheq.sh deploy` on this server, because it builds images here. Build them on a
  PC, then load them on the server: `docker save watheq-backend:<v> watheq-frontend:<v> | gzip | ssh hazem 'gunzip |
  docker load'`. Then, in `~/watheq/platform`, run `WATHEQ_VERSION=<v> ./watheq.sh start`, then
  `echo <v> > .version`.
- **The admin's first password:** `ssh hazem "grep ^FIRST_ADMIN_PASSWORD ~/watheq/platform/.env"`. The owner reads it
  himself. Watheq asks for a new one at the first sign-in.
- **Backups:** Watheq's are in `~/watheq/platform/backups`, encrypted with its `BACKUP_ENCRYPTION_KEY`. Keep that key
  off the server too. They are not copied off-site yet: set `BACKUP_REMOTE` (rclone) when the office picks a place.
