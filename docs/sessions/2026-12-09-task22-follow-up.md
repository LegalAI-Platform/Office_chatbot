# 2026-12-09 — TASK 22 (DECISIONS v1.119): the follow-up after the 24 hours, the window counter, voice notes in Chatwoot, the Urfi paper

Branch `feat/follow-up-template` (worktree `K:\wt\follow-up`), from `main` `acc7856` (v1.118). Approved by the owner: «ماشي، انا
عايزك تنفذ» on `TASK-22-prompt.md` (its recommended choices in section 5). **Not merged, not deployed.**

## What was done

| Part | What | Where |
|---|---|---|
| A | «📩 ابعت رسالة متابعة»: a Chatwoot macro writes that private note; the api sends `office_follow_up` (name + topic) or `office_follow_up_noname` through n8n; not while the window is open, once per silence; a refused send → note + task `follow_up_failed` | `Office.Application/Chatwoot/FollowUp.cs`, `ChatwootEndpoints.cs`, `Office.Infrastructure/Chatwoot/FollowUpStore.cs`, migration 0090 |
| A | The 24-hour labels on every Chatwoot conversation («الرد-مفتوح» / «باقي-أقل-من-ساعتين» / «محتاج-رسالة-متابعة») + attribute «الرد مفتوح لحد», every minute, Chatwoot called only on a change | `WindowLabelsWorker`, `ChatwootApi.SetWindowAsync`, `infra/chatwoot/setup.rb` |
| A | The counter on the task page in the panel («⏳ الرد اليدوي مفتوح: باقي …» / «🔒 الشات مقفول…») | `GET /api/panel/chatwoot/window`, `web/src/features/tasks/WindowCounter.tsx` |
| A | The refusal note for a staff reply outside the 24 hours points to the macro | `ChatwootText.NotSent` |
| A | The two templates in the catalog and in META-WA-TEMPLATES-SUBMIT | `n8n/templates/whatsapp-templates.json`, `n8n/workflows/META-WA-TEMPLATES-SUBMIT.json` |
| B | Every voice note / audio file goes into Chatwoot as a playable file (like a sticker), its words or «ما اتفرّغتش» under it; never `office-sensitive` | `ChatwootMirror.Playable` |
| C | Urfi: the divorce paper / death certificate is brought to the office: `urf_bring_paper` once when she becomes divorced / khul'd / a widow; `urf_send_documents` asks for the IDs only, then `urf_paper_at_office`; the offer and the panel say «(تتجاب المكتب)» | `Urf.cs` (`ToSend`, `Paper`), `HazemResponder.AfterUrf`, migration 0091 |

## Results

- `dotnet test tests/Office.UnitTests`: **1020 passed** (new: `Task119UrfPaperTests`, `UrfPaperTests`, `V119FollowUpRulesTests`, the
  V119 tests in `V117ChatwootEventsTests`).
- `dotnet build Office.sln`: 0 errors, 0 warnings.
- Panel (local Node, Docker was not running): `npm test` **141 passed**, `npm run build` OK.
- **Not run here:** the integration tests (they need the local Postgres in Docker; CI runs them on the PR). New/changed:
  `V119_the_api_reads_only_when_each_window_ends_and_still_no_whatsapp_table`, the word-for-word texts test (160 texts now,
  DECISIONS-v1.119 added). `hazem-e2e`, `wa-tests`, `healthcheck` were not run.

## Deviations and why

- **`urf_paper_at_office` is its own message**, not a second line inside `urf_send_documents`: each approved text is one
  message, and the line must appear only when there is a paper. Its words differ from the prompt's line («و{{paper}}
  تجيبوه…») because the paper is masculine or feminine: «ومش محتاج تبعت هنا [الورقة]، كفاية تجيبوا الأصل معاكم المكتب يوم
  الميعاد.» **The owner approves this wording before deploy.**
- **The trigger is a private note, not a label:** Chatwoot's API inbox webhook reliably sends `message_created`; a macro's
  `add_private_note` arrives through it with the staff member as sender. A person can also type the note by hand.
- **{{1}} (the name)** is the office's name for him, else the name he gave in full; otherwise the no-name template. The chat
  review of 2026-11-20/29 found words like «وي دفعت» stored as names at the name step.
- **The labels refresh every minute** (not 5 + an instant update): simpler, and Chatwoot is called only on a change.
- **{{2}} from an open staff task** was left out (no Arabic topic per task type in the backend); the other four sources and the
  fallback are in.
- **The panel's «المستندات» player for voice notes (5.8) was not built**: Chatwoot plays them now; the panel part is small and
  left for later.

## Needs the owner / real Meta

1. **Approve the wording** of `urf_paper_at_office` (above) and «Merge and deploy».
2. **Meta:** submit the two templates (the submit workflow, or by hand in WhatsApp Manager) and wait for APPROVED. Until then the
   macro gives a note and a `follow_up_failed` task. **The WhatsApp account needs a payment method** or no template goes out.
3. After deploy: `chatwoot-setup` (labels, attribute, macro), then a hard reload (Ctrl+Shift+R) for the staff.
4. On the real number: a voice note in a staff-held chat plays in Chatwoot (check Safari / Chatwoot's phone app with OGG).

## Next

- The chat review of 2026-11-20/29 (104 clients) found 10 kinds of problems (paid client told «ميعادك فات», the name step eating
  payment replies, urgent pushed on «النهارده», two questions per reply, government papers / army handled inconsistently, …):
  they need the owner's decisions before a task.
- **Urgent, not code:** the Anthropic key on the server is refused (401) and OpenAI has no credit: Hazem classifies nothing since
  2026-11-29 ~16:00.
