# 2026-12-23 — The backups' copy off the server (T-15), with Mohamed Emad

The owner asked whether the server is backed up, asked for a better idea than a copy on a PC, and chose Cloudflare R2.

- **Found:** Hazem's nightly backup works, but it is on the same disk as the data (302 MB in all).
- **Built:** `backup-offsite` (weekly complete sets, never deletes, pings healthchecks.io), `restore --offsite`, the monthly
  drill from R2 too, a healthcheck line. Off until the owner fills `OFFSITE_S3_*`: `docs/runbooks/backup-offsite.md`.
- **Fixed on the way:** `restore files --into-live` never put a file back. With `pipefail`, `head-object | grep 404` is
  always false. `backup` had the same line for a file that vanishes during the run. Both use `s3_gone` now.
- **Tested** on throwaway containers (two MinIO, two PostgreSQL), not against R2 itself, nor its lock rule.
- **Pending:** the owner's bucket, lock, key and checks; then the three commands under «Prove it» on the server.
