# TASK 22 — Re-open a client after WhatsApp's 24 hours: a follow-up template from Chatwoot, and a window counter for the staff (DECISIONS v1.119)

**Status: approved («ماشي، انا عايزك تنفذ», 2026-12-09, the recommended choices of section 5) and built as v1.119**; Part D
(files that do not open) parked by the owner. Report: `docs/sessions/2026-12-09-task22-follow-up.md`.
Branch `feat/follow-up-template`, from `main` (v1.118, `acc7856`). The texts in 2.1 and 2.3 are client- and staff-facing:
**they go out word for word only after the owner approves them**, and the template only after Meta approves it.

## 1. Why: the owner's words (2026-12-09)

> «أنا إيه اللي بيفتح كلامي مع العميل؟ التمبلت… لو العميل فتح معايا كلام، ده الكلام ده أنا بتكلم معاك بعد 24 ساعة من رسالة
> العميل… فهي بعت التمبلت خلاص، فالتمبلت كده كده بيتقبل في أي وقت… خلاص أنا كده العميل فتح كلام معايا… اتكلم معاه عادي…
> وعشان برضو الناس اللي هناك يبقوا واصله لهم الفكرة، هنحط كاونتر كده بسيط يبين لهم هم الوقت ده يقدروا يردوا على العميل مانوال
> ولا لا.»

**WhatsApp's rule:** a free reply can go out only within 24 hours of the client's last message. After that, only an approved
template. When the client answers the template, the 24 hours open again.

**What happens today:**
- A staff reply in Chatwoot after the 24 hours is refused. `app.wa_outbound_prepare` blocks it with `OUTSIDE_24H_WINDOW`.
- The staff member sees only a note: «العميل ما بعتش رسالة في آخر 24 ساعة…» (`ChatwootText.NotSent`, `Chatwoot.cs:579`).
- Nothing lets the staff reach the client again. The 12 templates are all for Hazem's own flows (reminders, the booking, the
  rating, the urgent alert). None is a general follow-up.
- The staff cannot see the window before they type. They find out only after they are refused.

So a client the office did not answer within 24 hours is lost, unless someone calls him by phone.

## 2. The rules

### 2.1 A new template `office_follow_up` (UTILITY; the owner approves the words, then Meta)

| name | category | body | button |
|---|---|---|---|
| `office_follow_up` | UTILITY | السلام عليكم {{1}}، معاك مكتب المستشار سعد فتحي سعد للمحاماة. حابين نكمّل مع حضرتك بخصوص {{2}}. برجاء الرد على الرسالة دي عشان نستكمل طلبك. | QUICK_REPLY «تمام، أنا موجود» |

- **{{1}} is the client's name** as Hazem knows it (`hazem.conversations` / the contact). Meta refuses an empty variable, and
  «السلام عليكم حضرتك» reads badly, so a client without a name needs another way. **To decide (5.2):** a second template
  without {{1}}, or a neutral word such as «يا فندم».
- **{{2}} names his request**, so Meta keeps the template UTILITY (a follow-up that names no transaction is usually re-classified
  MARKETING, which costs more and may be limited). Filled by the code, never by the AI, from what the office has open for him,
  first match wins:
  1. an open service order → its service name («طلب مراجعة العقد»);
  2. an open Urfi case → «طلب العرفي»;
  3. a held or booked appointment → «ميعاد الاستشارة»;
  4. an open staff task → its topic, if it has one;
  5. otherwise → «طلبك مع المكتب».
- **The catalog:** add it to `n8n/templates/whatsapp-templates.json` with an `example`. It is submitted the way the others were
  (the template submit workflow). **It is not used before Meta's status is APPROVED.**
- **Meta's side, for the owner:** each template message is charged by Meta. The WhatsApp account must have a payment method,
  or no template goes out at all (still unconfirmed, docs/backlog parked plan 2). Check it before go-live.

### 2.2 The staff send it from Chatwoot: «📩 ابعت رسالة متابعة»

- **A Chatwoot macro** of that name, created by `infra/chatwoot/labels.sh` beside «🤖 رجّع لحازم». It adds the label
  `follow_up_request` to the conversation, nothing else.
- **.NET reacts to the label** on Chatwoot's `conversation_updated` webhook (`ChatwootEndpoints.cs` handles only
  `conversation_status_changed` today):
  1. removes `follow_up_request` (so the macro can be used again later);
  2. checks the rules below;
  3. sends `office_follow_up` through n8n with every guard (`ActionType.SendTemplate`, as `ReminderNotices.cs:214`), with the
     idempotency key `chatwoot:follow_up:{conversationId}:{minute}`;
  4. posts its copy in Chatwoot as Hazem's message («[رسالة متابعة] …» with the filled words), then a note with the outcome.
- **When it is NOT sent (a note says why, in plain Arabic):**
  - the window is still open: «الشات لسه مفتوح، اكتب للعميل عادي.» (a template is not needed and costs money);
  - one was already sent and the client has not answered since: «اتبعتله رسالة متابعة يوم … ولسه ما ردش. استنى رده أو كلّمه
    تليفون.» (once per silence, never twice in a row: it annoys the client and Meta may limit the number);
  - the template is not approved yet, or Meta refuses it: the error in plain words, and an office task «كلّم العميل تليفون».
- **The conversation stays with the staff:** sending the template is a staff action (`StaffEvents.StaffReplied`), so Hazem does
  not jump in when the client answers. The 12-hour hand-back rule (B-12) counts from it.
- **The client's answer** (the button or any words) arrives as any message: the window opens, Chatwoot shows it, the staff
  reply as usual. Nothing in Hazem's flows changes.
- **The refusal note gets a hint:** when a staff reply is refused with `OUTSIDE_24H_WINDOW`, the note adds
  «لو عايز تكلّمه، دوس «📩 ابعت رسالة متابعة» من الماكروز.»

### 2.3 The counter the staff see

**In Chatwoot (where they reply):**
- One label on every WhatsApp conversation, kept current by .NET:

  | label | when | colour |
  |---|---|---|
  | `🟢-الرد-مفتوح` | more than 2 hours left | green |
  | `🟡-باقي-أقل-من-ساعتين` | 2 hours or less left | yellow |
  | `🔴-محتاج-رسالة-متابعة` | the 24 hours are over | red |

  (Chatwoot labels allow no spaces; the exact names are the owner's choice, 5.3.) The label shows in the conversation list, so
  the staff know before they open it.
- A conversation custom attribute **«الرد مفتوح لحد»** with the end time in Cairo time («الثلاثاء 3:35 م»), shown in the
  conversation's side panel. Empty when closed.
- **Not a live countdown:** Chatwoot cannot tick without changing its own code, which we do not do (T-24).

**In the panel:**
- On the client's card: «⏳ الرد اليدوي مفتوح: باقي 5 س 12 د» (live, ticking), or «🔒 الشات مقفول — ابعت رسالة متابعة من
  Chatwoot».

**Where the time comes from:**
- The truth is `app.wa_contact_windows.last_inbound_at` (n8n's schema). `office_api` is blocked from schema `app`, so add
  **one read-only SQL function** `app.wa_window_until(text[])`, `SECURITY DEFINER`, returning `(wa_id, until)` =
  `last_inbound_at + 24h`, with `GRANT EXECUTE … TO office_api` (migration `0090_follow_up_window.sql`). The same pattern as
  the other granted functions. No table grant, no other column.
- **The job:** a background service in .NET (beside the alert worker) runs every **5 minutes**:
  - it asks the function for the conversations Chatwoot has open (`hazem.chatwoot_threads`);
  - it sets the label and the attribute **only when they changed** (no Chatwoot call otherwise);
  - a client's new message also updates his label at once (on the Chatwoot mirror of the message), so a reopened chat turns
    green within seconds, not 5 minutes.
- A label at most 5 minutes late is fine. The send itself is always checked again by `app.wa_outbound_prepare`.

### 2.4 Kept as today

- Hazem's own template flows (the reminders, the booking, the rating, the urgent alert) are untouched.
- `whatsapp.send_restricted` / `test_recipients` and `hazem.open_to_all` guard the template like any send.
- Architecture v1.3: Meta only through n8n; .NET decides; no client-facing words in n8n.
- No file goes into Chatwoot (T-24).

## 3. The build

- **Migration `0090_follow_up_window.sql`:**
  - `app.wa_window_until(text[])` + the grant (2.3);
  - the staff texts of 2.2 in `hazem.texts` (the notes), if the notes are kept as texts like `ChatwootText` today, or as code
    constants if not (follow what `ChatwootText` does);
  - `hazem.follow_ups (id, wa_id, conversation_id, sent_at, by_staff, template_status, error_code)`: one row per attempt,
    for «once per silence» and for the reports.
- **`n8n/templates/whatsapp-templates.json`:** `office_follow_up` (2.1).
- **`infra/chatwoot/labels.sh`:** the macro, the three labels with their colours, the custom attribute definition. Safe to run
  again.
- **`.NET`:**
  - `Office.Application/Chatwoot`: `FollowUpAsync(conversationId)` (2.2), the refusal-note hint, `WindowLabel` (pure, unit-tested:
    hours left → label);
  - `ChatwootEndpoints.cs`: `conversation_updated` with `follow_up_request` in its labels → `FollowUpAsync`;
  - `Office.Infrastructure`: `FollowUpNotices` (fills {{1}} / {{2}}, sends, records) and `WindowLabelsWorker` (5 minutes);
  - the panel API: `window_until` on the client card (`/api/panel/...`, the endpoint the card already uses).
- **`web/`:** the counter on the client card (2.3), ticking every 30 seconds, no extra request.
- **Docs:** DECISIONS v1.119 (a new B rule for the follow-up, M-03 gets the template), `docs/runbooks/chatwoot.md` (the macro
  and the labels for the staff), the staff guide artifact, CLAUDE.md pointer.

## 4. Done when

- **Unit tests:**
  - `WindowLabel`: 24 h, 2 h 01 m, 2 h, 1 m, 0, −1 m, no message ever → the right label;
  - {{2}}: each of the five sources, and their order;
  - the follow-up refused: window open; one already sent and no answer since; template not approved; Meta error → the note and
    the office task;
  - sent: the template, the copy in Chatwoot, the note, the row, `StaffReplied`;
  - the client answers → a second follow-up is allowed again after the next 24 hours.
- **Integration tests** (throwaway database): `app.wa_window_until` returns only the asked numbers and only `until`;
  `office_api` still cannot `SELECT` from `app.wa_contact_windows`.
- **`hazem-e2e`** (stub, no Meta): the macro label → n8n gets a `send_template` `office_follow_up` with the filled body; outside a
  test number it is blocked as every send.
- **`web-test`**: the card's counter (open, under 2 h, closed).
- `backend-test`, `wa-tests`, `healthcheck` (and a check that the three labels and the macro exist in Chatwoot).
- **On the real number, after Meta approves the template** (the owner, from Chatwoot): a test client silent for more than 24 h
  gets the template; his answer turns the label green; the staff reply goes out.

## 4b. Part B — the client's voice note plays in Chatwoot (the owner, 2026-12-09)

> «انا عايز اعمل للاوديو بلاي باك… عشان اتفرغ ما اتفرغش انا اقدر اسمعه… العميل بعت لياسمين وهي مسنود اليها الشات… فهو مش
> هيعدي على الاي اي… فبالتالي مش هيتفرغ… انا هديله عادي النسخه بتاعت البلاي باك دي.»

**What exists today:**
- **The copy before the AI already exists:** n8n stores every voice note in `office-media` before it transcribes it (T-10:
  «مع الاحتفاظ بالتسجيل الأصلي»). Nothing is lost.
- **But the staff cannot hear it.** Chatwoot shows only «[🎤 رسالة صوتية]» and the words, or «— ما اتفرّغتش»
  (`ChatwootText.Client`, `Chatwoot.cs:613–645`). The panel's «المستندات» leave voice notes out (v1.117, item 196 of
  DECISIONS).
- So when the transcription fails (OpenAI's credit ran out on 2026-11-15) or the chat is Yasmeen's, nobody can know what the
  client said.

**The rule (general, whoever holds the chat):**
- **Every voice note and audio file goes into Chatwoot as a playable file**, the same way a sticker does since v1.117
  (`Sticker(m)` → `PostFileAsync`, `Chatwoot.cs:240–260`). The line under it stays: the words when transcribed, «ما اتفرّغتش»
  when not.
- It does not depend on who holds the chat. Hazem's chats get it too, so the staff can check what Hazem heard.
- **Transcription stays as it is**, in n8n, for every voice note (T-03 / T-10: n8n makes no business decision, so it cannot
  know the chat is Yasmeen's). Hazem still reads the words when he holds the chat; the staff get both.
- **Allowed by T-24:** T-24 keeps pictures and papers (`office-sensitive`) out of Chatwoot. Voice notes are in `office-media`,
  like stickers, and are not in that rule. **The owner confirms this (5.7).**

**The build:**
- `Chatwoot.cs`: `Sticker(m)` becomes `Playable(m)`: a sticker **or** `MessageType.Audio` with `Media.Status == Stored` in
  `office-media`, with its own MIME type and a file name such as `voice-<time>.ogg`.
- If reading or posting the file fails, the words alone go out, as for a sticker today. A voice note larger than Chatwoot's
  limit gets its line and «— افتحه من لوحة المكتب».
- **The panel (optional, 5.8):** voice notes in the client's «المستندات» with a player, for whoever works from the panel.

**Done when:**
- Unit tests: an audio message posts its file with the words; with a failed transcript, the file and «ما اتفرّغتش»; the file
  cannot be read → the words alone; a document or picture is still never posted.
- `hazem-e2e`: a voice note on a handed-off chat reaches Chatwoot as a file (stub storage).
- **On the real number:** a voice note to a chat held by a staff member plays in Chatwoot on the computer. WhatsApp voice
  notes are OGG/Opus: Chrome and Edge play them; **check Safari and Chatwoot's phone app** and say what happens.

## 4c. Part C — Urfi: the divorce paper or the death certificate is brought to the office, not sent (the owner, 2026-12-09)

> «لو هي مطلقة أو أرملة في الجواز العرفي. لازم يكون في وثيقة… لا بلاش تقول لها تبعت… تجيبها المكتب… لو هي مطلقة يبقى في
> كده تنبيه، يعني دي رسالة بسيطة.»

**Today (v1.68, `Urf.cs:75–100`):** `UrfCase.Documents()` puts «مستند الطلاق أو حكم الخلع» (divorced / khul) or «شهادة وفاة
الزوج السابق» (widow) in the one list, and after the receipt Hazem says `urf_send_documents`: «📎 دلوقتي ابعت هنا صور
المستندات: {{documents}}…». So she is asked to send it, and nothing tells her early that it is needed.

**The rules:**
1. **A notice when she answers the wife's-past question** with «اتطلقت أو اختلعت» or «أرملة» (button or words), before the
   next question, a new approved text `urf_bring_paper`:

   > تمام 🙏 يوم الميعاد لازم تجيبوا معاكم المكتب {{paper}}.

   `{{paper}}` = «مستند الطلاق أو حكم الخلع» or «شهادة وفاة الزوج السابق». Said once per case; a correction of the answer
   (v1.74) says it again with the new paper.
2. **The paper leaves the «send» list:** `Documents()` splits into `ToSend()` (the IDs, the witnesses' IDs, the old contract)
   and `ToBring()` (the divorce paper or the death certificate).
3. **`urf_send_documents` v2** asks only for `ToSend()`, and adds the reminder when `ToBring()` has one:

   > 📎 دلوقتي ابعت هنا صور المستندات: {{documents}}. المستشار هيراجعها قبل الميعاد.
   > و{{paper}} تجيبوه معاكم المكتب يوم الميعاد، مش محتاج تبعته هنا.

4. **The offer (`urf_choose_slot`) and the reminder of the appointment** list the paper with «(تتجاب المكتب)».
5. **«ورق العرفي ناقص» (v1.112)** counts only `ToSend()`: the brought paper never makes that task.
6. **The panel's Urfi page** shows the paper as «هتتجاب يوم الميعاد», not as missing.

**The build:** `Urf.cs` (`ToSend` / `ToBring`, unit-tested for first marriage, divorced, khul, widow, with and without own
witnesses), `HazemResponder` (the notice after the wife's-past answer; `urf_send_documents` v2), the missing-papers task,
`PanelUrf.cs`, migration `0091_urf_bring_paper.sql` (the two texts, after the owner approves them), `classify` unchanged.

**Done when:** unit tests for each wife's past; a divorced case from the first message to the documents step says the notice
once and never asks her to send the paper; the missing-papers task ignores it; every existing Urfi test stays green.

## 5. Decisions for the owner (recommendation first)

1. **The template's words** (2.1), as written or reworded. Meta must approve them before anything is sent.
2. **No name:** recommended **«السلام عليكم، معاك مكتب…»** from a second template `office_follow_up_noname` (same text without
   {{1}}). The other way: one template and «يا فندم» in {{1}}.
3. **The label names and the 2-hour yellow threshold** (2.3).
4. **Once per silence** (no second template until the client answers). Recommended. The other way: allow a second one after 3
   days.
5. **Who may send it:** every staff account linked to Chatwoot (recommended), or managers and lawyers only.
6. **Before go-live, on the owner:** the WhatsApp account's payment method in Meta Business (no template goes out without it).
7. **Voice notes in Chatwoot (Part B):** every voice note plays there, for every chat. Recommended. T-24 keeps pictures and
   papers out; voice notes are not in it.
8. **Voice notes in the panel's «المستندات» too** (Part B, optional): recommended yes, it is small.
9. **Urfi (Part C):** the texts `urf_bring_paper` and `urf_send_documents` v2, as written or reworded.
10. **Later, not in this task:**
    - Hazem sending the follow-up by himself (for example to a client who left after the price). That is marketing-like and
      needs its own decision.
    - Pictures and documents that «do not open» for someone (parked by the owner on 2026-12-09). Checked that day: all 72
      stored files are in storage, so it is about opening them, not keeping them; who, where and what she sees are still
      unknown.
