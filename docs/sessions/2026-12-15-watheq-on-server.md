# 2026-12-15 — v1.121 deployed, Watheq's side checked, Watheq on Hazem's server with ceilings on both

One session with Mohamed Emad (the owner). Everything below is merged and running on the server, each step on the owner's
word.

## v1.121 (B-04.1, «قضيتي وصلت لإيه»)

- **#174 (Ahmed Amin):**
  - I reviewed it first («راجعه الأول»). There were 4 problems to fix before merging:
    - the client's ID digits were asked even with Watheq down;
    - any 4-digit amount was read as the answer;
    - a voice-note answer reached the AI;
    - typing the case number at the pick step failed.
  - I fixed the 4 on his branch («أيوه، صلحهم»). The fixes are recorded in DECISIONS-v1.121.
  - Squash-merged as `fb35224` and deployed. Healthcheck 181/181.
- **The approval:** the owner confirmed it himself («أيوه، وافقت»); before, it had only been relayed by Ahmed.
- **`hazem.case_status` stays off.** The lawyer reviews the 33 draft texts first.

## Watheq's side (Ahmed Amin)

Ahmed merged his own PRs on 2026-12-15, with no review:

| Repository | PR | What |
|---|---|---|
| watheq-backend | #2 | the Hazem API |
| watheq-backend | #3 | fixed the migration chain |
| watheq-frontend | #1 | «إخفاء عن حازم» |
| watheq-platform | #2 | `HAZEM_API_KEY` |

What I checked:
- There is one Alembic head (`0038_hazem`).
- `tests/test_hazem.py` passes 9/9.
- The response shape, the error codes and all 9 decision values match `WatheqClient`/`CaseStatus`.
- The readiness probe gets `expired`.
- No secret is in the diffs.

Before that:
- `OCR_ENABLED` was added to Watheq (watheq-backend#1, watheq-platform#1). The owner: «وقف الـ OCR» on the shared server.

## Watheq on Hazem's server

The owner wanted Watheq on the same server, «limit لحازم وlimit لوثّق … عشان الاتنين ما يخشوش على بعض». He approved the
numbers and «طبّق دلوقتي». The full picture is in `docs/runbooks/watheq.md`.

| PR | What | On the server |
|---|---|---|
| #176 | Ceilings on every Hazem service that had none. `watheq_link`. `watheq.<domain>` on the edge. The runbook. | `0414b16`, healthcheck 181/181 |
| watheq-platform #3 | `docker-compose.beside-hazem.yml` (ceilings, `cpu_shares` 256, `oom_score_adj` 300, no public port). `site-proxied.conf`. The scripts read `COMPOSE_FILE`. | `~/watheq` |
| watheq-platform #4 | The landing page at `/` for a visitor. | `~/watheq` |
| watheq-frontend #2 | The `watheq_in` cookie: someone signed in gets the app's home at `/`. | image `v20261215b` |

### The ceilings

They are based on Prometheus from the server's first 15 days (2026-11-30 → 12-15). Hazem peaked at 3.5 GB of 7.75 GB,
and at 62% CPU. Hazem's ceilings are 1.5 to 2 times each service's peak, with the largest for n8n (1.5 GB). Watheq's add
up to about 3.1 GB. Under contention Hazem gets the CPU first, and the kernel stops Watheq first if memory runs out. At
rest after the install, all containers together used 3.6 GB, Watheq's 555 MB of it.

### How it was installed

- **The code:** the server has no GitHub access. Watheq's platform and landing repositories reached it as git bundles.
- **The images** (backend, frontend, and the office's own MinIO) were built on a PC and loaded on the server
  (`docker save | ssh … docker load`). The server never builds them, because a build would take both cores. The pinned
  `minio/minio` digest no longer pulls.
- **Watheq's `.env`:** its secrets were made on the server by `openssl` and never shown.
  - Fresh install. The first admin is the owner's e-mail; Watheq made him change the password at his first sign-in.
  - `OCR_ENABLED=false`, two web workers, one worker process.
- **Hazem's `.env`:** has `WATHEQ_BASE_URL=http://watheq-nginx/api/integrations/hazem`, and `WATHEQ_API_KEY` copied
  from Watheq's `HAZEM_API_KEY` without being shown. A probe with a bogus token got `expired`, so the key matches.
- **Cloudflare:** the tunnel `hazem-server` has one more route, `watheq.hazem-office.tech` → `http://edge:8081`. Its DNS
  record was created with it. I added it from the owner's dashboard («ضيفه إنت من الـ browser»).
- **Watheq's cron** was added beside Hazem's nightly 03:00 line. Backup at 02:30, restore test Sundays 04:00, the check
  every 5 minutes.
  - The first backup passed. So did a restore test (the throwaway database is capped at 768 MB and 1 core).
  - `watheq.sh check` reported «all good».
- **Recreated by hand:** `tunnel-named`. `deploy.sh` doesn't recreate it, so its ceiling needed
  `docker compose --profile tunnel-named up -d --no-deps tunnel-named`.

### Checked from outside

| Address | Result |
|---|---|
| `https://watheq.hazem-office.tech/` | the landing page |
| `/login` | the app |
| `/style.css` | the landing page's file |
| `/api/health` | 200 |
| `/api/integrations/hazem/cases` | 404 at the edge |

## Deviations

- **Ahmed's merges:** he merged without the review the message to him asked for. His four PRs were checked afterwards,
  above.
- **Upgrading Watheq:** `watheq.sh deploy` is not used on this server, because it builds images. Upgrades follow the
  runbook: build elsewhere, then load.
- **Version labels:** the backend image reports `v20261215-52a6a6e`, while `.version` says `v20261215b` (the same backend
  image, re-tagged with the new frontend). Harmless.

## Still open

- **Off-site backups for Watheq:** none yet. `BACKUP_REMOTE` (rclone) needs a place the office picks.
- **Watheq's keys:** the owner keeps `BACKUP_ENCRYPTION_KEY` and `FIELD_ENCRYPTION_KEY` off the server.
- **The first admin password:** the owner may delete `FIRST_ADMIN_PASSWORD` from Watheq's `.env`, now that it has been
  changed.
- **Cloudflare WAF:** `watheq.` has no Egypt-only rule, unlike `chat.`. That is the owner's call.
- **Case status:** the lawyer reviews the 33 case-status texts. Then the owner turns `hazem.case_status` on.
- **Ahmed's question:** whether the next hearing follows an «أخرى» decision is still open with him.
- **#175 (Ahmed's chats):** not merged, waiting for the owner.
- **The 2026-11-04 chat on `main`:** it still shows the old server's address in 4 «Last login» lines.

## What the next task needs

- Read `docs/runbooks/watheq.md` before touching either compose project.
- Hazem must be up before Watheq's nginx, which needs `watheq_link`.
- A Watheq upgrade means building the images on a PC, `docker load` on the server, then
  `WATHEQ_VERSION=<v> ./watheq.sh start` and writing `.version`.
