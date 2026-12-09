# 2026-12-01 — Server migration to a new Hostinger KVM 2 VPS

Migration session (2026-11-30 → 2026-12-01) moving the running stack from the old Hostinger VPS (`[REDACTED: host-old]`) to a fresh Hostinger KVM 2 VPS on a new Hostinger account (`[REDACTED: host-new]`). Deployed code stayed at commit `15e17a1` (`v1.118`); no application code, database schema, or n8n workflow was changed.

Full cleaned conversation: [`docs/chats/ServerMigrationAntigravity.md`](../chats/ServerMigrationAntigravity.md).

## What changed

| Area | What was done | Notes / location |
|---|---|---|
| New VPS provisioned | Hostinger KVM 2 (2 vCPU, 8 GB RAM, 100 GB disk, 8 TB bandwidth), Paris 2 (France), Ubuntu 24.04 LTS Plain OS | No panel, no Monarx, no Hostinger Docker Manager |
| Hardening (`deploy/server-setup.sh`) | Ran as `root`: apt upgrade, unattended-upgrades (04:30 Cairo auto-reboot), user `office`, `/opt/office`, key-only SSH (`00-office.conf`), `ufw` (SSH only) + `fail2ban`, Docker `29.10.1` + Compose `v5.8.1`, `Africa/Cairo` timezone, 2 GB `/swapfile` | SSH access verified as `root` and `office` |
| GitHub & GHCR auth | Copied read-only deploy key (`~/.ssh/office_chatbot_deploy` + `~/.ssh/config` `Host github-office`) and `~/.docker/config.json` (`ghcr.io` auth) from old server; cloned repo into `/opt/office` | Checked out on `main` at `15e17a1` |
| Data & `.env` migration | Stopped old stack (`docker compose --profile '*' down`), exported all 9 volumes (`deploy/volumes.sh export`, 358 MB total), transferred `/opt/office/.env` (`chmod 600`) via SFTP, synced volume archives via `rsync` over a temporary `office@old -> office@new` SSH key, imported via `deploy/volumes.sh import` (`SHA256SUMS` verified) and removed `/home/office/move` on new server | Old server stack stays stopped; `/home/office/move` archive folder still exists on old server until VPS expires |
| Services started | Pulled `api`, `web`, `tools`, `preflight` (`sha-15e17a1`); brought up core stack, `tunnel-named`, and `monitoring` (`scripts/linux/monitoring.sh up`) | 25 containers running (`healthy` / `running`) |
| Nightly cron | Installed `0 3 * * * /opt/office/scripts/linux/nightly.sh >> /home/office/nightly.log 2>&1` in `office` crontab | Runs nightly at 03:00 Cairo |
| Local PC SSH | Updated `~/.ssh/config` (`Host hazem`) to point to `[REDACTED: ip-new]` | Key `~/.ssh/hazem_ed25519` |
| Old VPS & domain | Old Hostinger KVM 2 subscription cancelled (expires `2026-12-30`). Domain `hazem-office.tech` left on old Hostinger account (expires `2027-10-30`) | Cloudflare DNS + Named Tunnel unchanged; routes traffic to new server |

## Checked

- `tunnel-named` logs: QUIC and HTTP/2 prechecks passed; 4 Cloudflare edge connections registered (`cdg17`, `cdg07`).
- `scripts/linux/healthcheck.sh` (before `restore-drill` / `backup.sh`): **178 passed, 2 failed, 2 warning(s)** — both failures were `monthly restore drill` not yet run on the new server.
- `docker compose run --rm tools restore-drill`:
  - `VERIFY OK: 51 tables, the same as in office.`
  - `VERIFY OK: 160 tables, the same as in n8n.`
  - `VERIFY OK: 110 tables, the same as in chatwoot.`
  - `FILES: 150 in manifest_20261130-030004_7af3326679df.json.enc, 5 checked OK, 145 missing or damaged.`
- `scripts/linux/backup.sh`: succeeded (`office_20261130-235231.dump.enc`, `n8n_20261130-235231.dump.enc`, `chatwoot_20261130-235231.dump.enc`, `files: 150 in the office, 116 new copied`, `116 no longer named by any manifest, deleted`).
- Public endpoints via Cloudflare Tunnel (from Paris VPS):
  - `https://wa.hazem-office.tech/healthz` → `200`
  - `https://panel.hazem-office.tech/login` → `403` (blocked by Egypt-only Cloudflare WAF rule, expected from France).

## Pending / notes for the next agent

1. **Re-verify `restore-drill` and `healthcheck.sh` on the new server:** `restore-drill` reported `145 missing or damaged` against the imported `2026-11-30 03:00` manifest before `backup.sh` ran and synced `116` new objects; neither `restore-drill` nor `healthcheck.sh` was re-run afterward in that session. Check `nightly.log` / `ops_runs` or run `restore-drill` + `healthcheck.sh` to confirm all 150 files decrypt cleanly and healthcheck passes 180/180.
2. **Temporary SSH key between old and new server:** the migration generated `~/.ssh/id_ed25519` on the old server and appended its public key to `/home/office/.ssh/authorized_keys` on the new server for `rsync`. Remove that extra entry from `/home/office/.ssh/authorized_keys` on the new server if you want only the owner's keys there.
3. **Domain ownership (`hazem-office.tech`):** still on the old Hostinger account (valid until `2027-10-30`). Move it to the new Hostinger account (or Cloudflare Registrar) before renewal once an accessible recipient inbox is set on the target Hostinger account.
