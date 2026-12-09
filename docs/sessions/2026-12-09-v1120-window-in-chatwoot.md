# 2026-12-09 (evening) — after TASK 22: v1.119 deployed, the follow-up store fix, v1.120 (the 24 hours inside Chatwoot), the two templates at Meta

The same session as `2026-12-09-task22-follow-up.md` (read that first), after it was written. Everything below is merged
into `main` and deployed on the server, each time on the owner's word («ميرج وديبلوي كل التعديلات», «Merge and deploy
#171», «بعد ما تخلص ارفع … اعمل ميرج واعمل ديبلوي»). The chat of this part is `docs/chat-history/2026-12-09-emad-part2.zip`.

## What was done

| PR | What | On the server |
|---|---|---|
| #167 | TASK 22 / v1.119 as in `2026-12-09-task22-follow-up.md`: migrations 0090–0091, the n8n workflows imported again, `chatwoot-setup` (labels, attribute, macro) | `ea05b4f`, healthcheck 181/181 |
| #170 | The cleaned chat of 2026-12-09 up to 19:19 UTC | docs only |
| #171 | v1.119 fix: `FollowUpStore` read its rows with PascalCase aliases, but EF's raw `SqlQuery<record>` maps by the context's snake_case names, so the window-labels worker failed every minute after the deploy. The aliases are snake_case now, and an integration test reads the real tables (`V119_the_follow_up_store_reads_the_real_tables`) | `6c662ed` |
| #172 | v1.120 (DECISIONS-v1.120), below | `2f13a2c`, healthcheck 181/181 |

**v1.120, WhatsApp's 24 hours inside Chatwoot.** The owner: the staff work in Chatwoot, so the window must show there first;
the panel's counter stays.

- **The attribute «الرد مفتوح لحد»** shows a real day and time («الخميس 10/12 3:35 م», `WindowLabel.When`), not «النهارده» or
  «بكرة». `window_until_at` (ISO) is set beside it for the tab.
  - When the client writes again, only the attribute changes (the label stays). `hazem.chatwoot_threads.window_until`
    (migration 0092) remembers what Chatwoot shows.
  - The custom attributes are merged before the POST, because Chatwoot replaces them all.
- **A private note at each change** (`WindowNote.For`), only in conversations the office holds (`human_handoff`, B-12):
  - less than two hours left;
  - closed (it points to the macro «📩 ابعت رسالة متابعة»);
  - open again when the client writes.
- **The tab «⏳ وقت الرد»** is a Chatwoot Dashboard App, not a change to Chatwoot's code.
  - It is one static page, `infra/chatwoot/apps/window.html`, served by Chatwoot itself
    (`./infra/chatwoot/apps:/app/public/hazem:ro`).
  - It reads the open conversation from Chatwoot's `appContext` message and refreshes every 20 seconds.
  - It shows a ring counting the last two hours and the state: open, less than two hours, closed with what to do, or
    unknown. It has light and dark themes, and the date stays in order in RTL.
  - `setup.rb` creates or updates the app with `?v=<sha10>` in its URL, because Chatwoot caches `/public` for a year.

**The two templates at Meta** (2026-12-09 20:29 UTC, the owner's «اه»):
- `META-WA-TEMPLATES-SUBMIT` was run on the server. `office_follow_up` and `office_follow_up_noname` got HTTP 200,
  `PENDING`, category `UTILITY`. The other 12 were already `APPROVED` and were skipped.
- `APPROVED` reaches `app.wa_templates` by itself: through the webhook `message_template_status_update`, or else the 6-hour
  sync. Until then `META-WA-SEND-TEMPLATE` refuses the template.

**The AI, fixed earlier the same day (#169, the server's `.env` and n8n).** The key problem of 2026-11-29 (see `Next` in the
TASK 22 file) is solved: Hazem understands again.
- Claude Opus 5.5 goes through OpenRouter: `ANTHROPIC_BASE_URL=https://openrouter.ai/api` and
  `ANTHROPIC_MODEL=anthropic/claude-opus-5.5`. The writer is `anthropic/claude-haiku-5.5`, and the OpenAI path stays as a
  fallback, also through OpenRouter.
- Voice notes are transcribed through OpenRouter too: `ai.openai_base_url`,
  `ai.transcription_model=openai/gpt-4o-mini-transcribe`, and the credential `openai-transcription`.
- The owner typed the keys on the server. None is in the repo or in the chat.

## Results

- #171 and #172: CI was green before each merge.
- After #172's deploy:
  - healthcheck 181/181, and the Dashboard App exists;
  - 252 of 261 conversations have `window_until_at`. The other 9 have no message from the client in WhatsApp's tables.
- The tab's page was checked before the PR on a local page that imitates Chatwoot, in five cases: open, less than two hours,
  closed, the client writing after the attribute was set, and no data.

## Needs the owner / real Meta

1. **Meta's review** of the two templates (`PENDING`). Until they are `APPROVED`, the macro answers with a note
   («… غالبًا Meta لسه ما وافقتش على القالب، أو مفيش وسيلة دفع …») and a task «كلّم العميل تليفون».
2. **A payment method on the WhatsApp account** in Meta Business. Without it, no template goes out even when approved. The
   owner set this aside for now (2026-12-09).
3. **The staff** do a hard reload (Ctrl+Shift+R) in Chatwoot to see the tab.
4. **Still open from TASK 22:** on the real number, check that a voice note in a staff-held chat plays in Chatwoot (Safari, and
   Chatwoot's phone app with OGG).

## Next

- The chat review of 2026-11-20/29 found 10 kinds of problems (see `2026-12-09-task22-follow-up.md`). They need the owner's
  decisions before a task.
- Set aside by the owner:
  - photos and documents that do not open («سيبك من موضوع المستندات»);
  - the panel's player for voice notes.
