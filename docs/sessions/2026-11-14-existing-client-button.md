# 2026-11-14 — v1.116: «📁 أنا موكل حالي», a current client reaches the office from the welcome

Mohamed Emad's session, right after v1.115 went out (23:10). Branch `feat/existing-client-button` (worktree `K:\wt\cw-username`), from `main` at 65e7ee2.

## What he asked

He asked: «لو موكل حالي دخل عندي… كنت عايز اضيف زرار موكل حالي تحت في الخدمات… بحيث ان لما يدوس عليه يتبعت على طول مهمة ان في حد عايز يكلم موظف في المكتب». He also asked «قول لي هي حلوه ولا لا».

What the code showed (read only):
- **The services list is full.** With the booking on it has 10 rows, the most WhatsApp allows. n8n checks it too: 10 rows in a list, 3 buttons, 20 letters a button.
- **The welcome has room.** It shows two buttons, and WhatsApp allows three.
- **A client on the list never sees the welcome.** He is asked «حضرتك بتتابع موضوع قائم مع المكتب، ولا عايز استشارة في موضوع جديد؟» with no buttons.
- **A client not on the list** reaches the office only if the AI reads «عندي قضية عندكم».

He chose the welcome's third button («1»). On the plan with its two texts he also answered «1», which was «تمام نفّذ».

## What changed

| What | Where |
|---|---|
| The two texts: `btn_existing_client` «📁 أنا موكل حالي» and `existing_client_follow` | migration `0087_existing_client_button.sql` |
| The welcome's buttons, under the welcome, «أهلًا بحضرتك تاني» and «أنا حازم…». «📁 أنا موكل حالي» is third while both texts are approved; with either one off, the two buttons as before | `HazemResponder.WelcomeChoices`, `Plan.ClientButtonOn` |
| The listed client's question, with «📁 أنا موكل حالي» and «خدمات المكتب» under it | `AnswerExistingClient` |
| The press, read by code (`sv:client`). It sends the answer word for word and makes a current client's task (`existing_client_message`), which goes to his own staff member when his number is on the list. The intake is handed to the staff, and with Chatwoot on the conversation goes to the office (B-12). If the answer was switched off after the button went out, the neutral `existing_matter` goes instead | `Flow.FollowMatter`, `ServiceRow.Client` |
| The answer promises a person, so v1.115's office hours line follows it outside the hours | `OfficeAnswersKeys` |
| The writer is told the welcome's buttons may be three | `Writing.cs` (`welcome`, `welcome_choose`) |
| Docs | DECISIONS-v1.116 (the 1.116 block, B-01, B-04), CLAUDE.md, START-HERE |

## Checked

- `dotnet build` (warnings are errors): clean.
- Unit tests: 962 of 962. 8 of them are new, in `V116ExistingClientButtonTests`:
  - the welcome's three buttons, and two with either text off;
  - the press with Chatwoot on and off;
  - the listed client's question, and his staff member's task;
  - 21:52, with the line after it and the task due at 10:00;
  - the answer switched off.
- The CI runs the integration tests; Docker is not running on this PC:
  - the DECISIONS texts check, which now reads DECISIONS-v1.116 and counts 155;
  - a new test of the button through the real API and database (`HazemConversationApiTests`).

## For the owner

- After the deploy, every new client sees the third button under the welcome.
- Anyone can press it. The task page's «النوع» says whether his number is on the list: «موكّل حالي» or «عميل جديد».
- His words after the press reach the staff in Chatwoot. They are not added to the panel's task while the conversation is with the office, the same as with «أكلم حد من المكتب» today.
- The services list did not change.
