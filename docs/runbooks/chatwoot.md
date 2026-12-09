# Runbook: Chatwoot, the staff's conversations (TASK 07b)

Chatwoot Community Edition `v4.19.1-ce` at http://127.0.0.1:3000 (this machine only until
TASK 14). DECISIONS v1.10 T-24. It is linked to the .NET API by an **API inbox** and never to
WhatsApp or Meta: every reply goes Chatwoot → api → n8n → Meta, with every guard.

## How it works

| What | Where it goes |
|---|---|
| A client's message and Hazem's replies | copied into Chatwoot by the api every few seconds (`hazem.chatwoot_turns`); one conversation per client. A picture or a paper shows only its kind and its caption, and (1.117) a link under it to that client's files in the panel's «المستندات» (`Panel:PublicUrl`, https only). A voice note shows its transcript, or «— ما اتفرّغتش» when it could not be written out. (1.117) A sticker shows as it is (the media bucket only) |
| A staff member's reply | Chatwoot's webhook (signed) → api → n8n → WhatsApp, once (`hazem.chatwoot_replies`). Hazem then stays quiet with that client (B-12). (1.117) The reply that brings the office in (Hazem had the client, or no staff message for 12 hours) is preceded by «معاك [الاسم] من مكتب…» (`staff_joined`), the first name of the panel account linked to that Chatwoot user; none without one |
| A reply n8n refuses (outside the 24 hours, not a test number…) | a private note in the conversation, in Arabic |
| **Resolve** in Chatwoot, labelled «🤖 رجّع لحازم» since 1.117 (`infra/chatwoot/labels.sh` changes Chatwoot's Arabic words at its start; each staff member reloads once, Ctrl+Shift+R; the healthcheck warns if a newer Chatwoot keeps its own words) | the client goes back to Hazem (the owner's choice), hears «معاك حازم تاني…» (`hazem_back`, 1.117; outside the 24 hours a note says it could not go), with a private note |
| **(1.113)** The macro «🤖 رجّع لحازم» (the conversation's side panel → Macros → ▶) | the same as Resolve: its only action is `resolve_conversation`. The owner asked for a named button on 2026-11-14 («اعمله»). It is global, made by «حازم (النظام)» (the account's only administrator), and every agent may run it. It lives in Chatwoot's database, so a new install makes it again: Settings → Macros → one action «Resolve conversation», visible to everyone |
| Assigning a conversation to someone | changes nothing for Hazem: he stays quiet only after a staff member writes to the client |
| A file or photo sent from Chatwoot | not sent (text only); a private note says so |
| **(1.119)** A voice note | plays in Chatwoot as a file (the media bucket only), its transcript or «— ما اتفرّغتش» under it, whoever holds the client |
| **(1.119)** WhatsApp's 24 hours | a label on every conversation, kept by the api every minute: «الرد-مفتوح» (green), «باقي-أقل-من-ساعتين» (yellow), «محتاج-رسالة-متابعة» (red); the attribute «الرد مفتوح لحد» (a date since 1.120, and moved when the client writes again); after the 24 hours, the macro «📩 ابعت رسالة متابعة» sends the follow-up template (not while a free reply can still go, once per silence) |
| **(1.120)** The window, inside the conversation | in a conversation the office holds, a private note when it falls under two hours, when it closes, and when the client writes again after that (never on a conversation's first label); and the tab **«⏳ وقت الرد»** beside the messages: a Dashboard App (`infra/chatwoot/apps/window.html`, served by Chatwoot at `/hazem/window.html`), a big countdown with a ring, green / yellow (the ring then measures the last two hours) / red with the steps to the follow-up. `chatwoot-setup` makes the labels, the attribute, the macro and the tab; after a change to the page run it again (the tab's address carries the page's hash, Chatwoot keeps static files a year) |

## Accounts

- Every active panel account has a Chatwoot user, made automatically: **everyone is an Agent**
  (the manager too) and a member of «واتساب (حازم)», and **sees every conversation** (the owner's
  choice; the free edition cannot limit a staff member to their own clients). A disabled account
  is taken out of Chatwoot. The api re-checks every account every 10 minutes.
- Only «حازم (النظام)» is an Administrator: nobody can connect WhatsApp to Chatwoot directly or
  move its webhook.
- People open Chatwoot from the panel: **المحادثات → افتح المحادثات**, or **افتح المحادثة في
  Chatwoot** on a task. A one-time link signs them in: no Chatwoot password.
- «حازم (النظام)» (`hazem@office.invalid`) is the api's own user. Nobody signs in as it.

## Set up (once, and after new tokens)

1. `.env` has `CHATWOOT_SECRET_KEY_BASE`, `CHATWOOT_DB_PASSWORD`, `CHATWOOT_REDIS_PASSWORD`,
   `CHATWOOT_PLATFORM_TOKEN`, `CHATWOOT_BOT_TOKEN`, `CHATWOOT_WEBHOOK_TOKEN` (from `gen-secrets`).
2. `docker compose up -d` (the first start creates Chatwoot's database; a few minutes).
3. `scripts/windows/chatwoot-setup.ps1` (or `scripts/linux/chatwoot-setup.sh`). It prints the
   account and inbox ids, never a token, closes Chatwoot's first-run page, and turns
   `handoff.enabled` on («موظف» hands the client to the staff). Safe to run again.
4. `docker compose up -d api` so the api picks up the tokens. `healthcheck` checks Chatwoot.

## When something is wrong

- **A client's messages do not appear:** `healthcheck` ("no turn waits more than 10 minutes").
  The api retries by itself (30 s, 1 min, 2 min … up to an hour). `docker compose logs api | grep Chatwoot`.
- **A reply did not reach the client:** look for the private note in the conversation; the
  reason is also in `hazem.chatwoot_replies.error` and `hazem.send_results`. A note «مش متأكدين»
  (state `unknown`) means n8n did not answer in time: check `hazem.send_results` for
  `chatwoot:<message id>` before anyone sends it again.
- **Known:** Hazem's replies appear in Chatwoot as Hazem decided them, even if n8n then refused to
  send one (outside the 24 hours, for example).
- **«Invalid webhook URL» in `chatwoot-sidekiq`'s log:** `SAFE_FETCH_ALLOW_PRIVATE_NETWORK` must be
  `true` (Chatwoot calls the api on the Docker network). Review this before TASK 14.

## Backup

`backup` dumps `chatwoot` with `office` and `n8n`. Restoring it is TASK 13 (security and backup):
until then `pg_restore` into a new database on `chatwoot-db` by hand.
