# The backups' copy off this server (Cloudflare R2)

Every night, right after the backup, `nightly.sh` runs `backup-offsite`: the newest dump of the three databases and every
client file go to an R2 bucket. Everything is encrypted with `BACKUP_ENCRYPTION_KEY` before it leaves: Cloudflare can read
nothing. Watheq uses the same bucket, under `watheq/` (its own `platform/DEPLOY.md` §2, step 4).

## How it is kept

- `hazem/<Monday's date>/…`: every week is a **new, complete set**; the manifest is written last, so a week that has one is complete.
- The bucket's own rules are by age alone: **locked for 38 days, deleted after 40.** Any night of the last 30 days can be
  restored whole (its files were copied up to 7 days before it).
- The script never deletes and never overwrites, and its key cannot remove the lock. Whoever takes over this server
  cannot destroy the copies.
- A file deleted from the office leaves the off-site copy within 40 days of the last night it was backed up from the office.

## Setting it up (the owner, once)

1. **The bucket.** Cloudflare → R2 → Create bucket: a name of your choice, private (no public access, no custom domain).
2. **The lock.** The bucket → Settings → Bucket lock rules → Add: no prefix (every object), 38 days.
3. **The expiry.** Same page → Object lifecycle rules → Add: no prefix, delete objects 40 days after upload.
4. **The key.** R2 → Manage API tokens → Create: **Object Read & Write**, on this bucket **only**. Never an Admin one: it
   could remove the lock. Cloudflare shows the secret once.
5. **The alarm.** healthchecks.io → two checks: «hazem» (period 1 day, grace 2 hours) and «watheq» (period 6 hours, grace
   2 hours), each with your e-mail or Telegram. Each gives a ping address.
6. **On the server**, typed by the owner, never in a chat: in `.env` of Hazem and in `~/watheq/platform/.env`, fill
   `OFFSITE_S3_ENDPOINT` (`https://<account id>.r2.cloudflarestorage.com`), `OFFSITE_S3_BUCKET`,
   `OFFSITE_S3_ACCESS_KEY_ID`, `OFFSITE_S3_SECRET_ACCESS_KEY`, and `BACKUP_PING_URL` (each its own).
7. **Keep `BACKUP_ENCRYPTION_KEY` of both systems off the server** (a password manager, or paper in the safe). Without them
   the copies in R2 are useless.
8. **Prove it:**

```bash
docker compose run --rm tools backup
docker compose run --rm --no-deps tools backup-offsite     # «OFFSITE OK: …»
docker compose run --rm tools restore-drill                # restores from here, then from R2
```

## Reading it back

```bash
docker compose run --rm tools restore list --offsite
docker compose run --rm tools restore office latest office_restored --offsite    # and n8n, chatwoot
docker compose run --rm tools restore files latest --into-live --offsite
```

`--offsite=2026-12-21` reads that week. After losing the server: the steps of
[backup-restore.md](backup-restore.md), with `--offsite` on every `restore`. The monthly drill does the same check.

## When it fails

The managers get the backup alert, with `offsite_failed_at_<step>` in `hazem.ops_runs`, and healthchecks.io e-mails the
owner. `list_there` or `copy`: R2's key or the network. `newest_<db>`: the backup itself did not run. Run
`backup-offsite` again: it copies only what is missing.
