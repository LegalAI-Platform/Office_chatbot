# 2026-12-23 — After an Urfi refusal, no way in starts the case again empty (Chatwoot conversation 660)

The owner asked to read and analyse conversation 660, then «شوف السبب» and «جهّزه بس اهم حاجه حل عام». No client's number
or name is in this file.

## What happened

| Time | Client | Hazem |
|---|---|---|
| 10:18–10:20 | an Urfi marriage: 29 and 36, her first marriage, «متوفين» for the guardian | case 1 asked the ages, her past, the guardian; refused for no guardian (`urf_no_guardian`) |
| 10:21 | «يعني مطلوب حد من اهل الزوجه كشاهد ولا ايه بالظبط» | read as `office_info` (a question about the service, as the prompt's rule 16 says); the closing text after a refusal (B-11.1, 1.71) covers other intents only, so the Urfi service **started case 2, empty**: the ages again |
| 10:21 | «مش هي وصية على نفسها بعد التلاتين؟» | answered with `urf_guardian_needed` («أيوه، لو دي أول جوازة…»), then the ages **a third time** |
| 10:22 | «ما انا وضحتلك سنها ٣٦» | one number, and case 2 had no ages: «اكتبلي السن بالأرقام» |
| 10:22–10:23 | the ages, her first marriage | the guardian question again |
| 10:26 | — | a staff member took over and explained the rule |

The same symptom (a new case from the first question after the guardian refusal) was fixed in 1.71 for «ليه كده», and the
refused case was made to reopen with what changes it in 1.72, 1.82 and 1.114. Each fix covered the messages of the chat it
came from. On the server this is the first refusal (of 5: 4 for the guardian, 1 for the age) that a new case followed.

## The fix

- **`HazemResponder.StartUrf`**, the one place every way into an Urfi case ends: while a refusal of the same kind is in its
  24 hours (`AgeRefusal`, B-11.1), it never starts a case empty, whatever the AI read the message as.
  - What the message changes (a guardian named, an age corrected) goes on from the refused case with all its answers
    (`Reopen`, as 1.72 / 1.114). The refused case stays as it was.
  - Otherwise the closing text that says the rule (`urf_guardian_closed` / `urf_age_closed`), twice at most, then silence
    (B-11.1).
  - A refused marriage does not stop an Urfi divorce, nor the other way round.
- DECISIONS-v1.122, item 3.

## Tests

- `UrfAfterRefusalTests`:
  - conversation 660 replayed;
  - every intent the classifier can answer (`Enum.GetValues<Intent>()`), so an intent added later is covered too;
  - nine readings of a message about the same marriage;
  - the closing text twice at most;
  - a guardian named in a new request goes on with the ages;
  - a divorce after a refused marriage;
  - the age refusal.
- Before the fix, 6 of them failed: conversation 660, `office_info` with `service_detail` and `service_check`, the closing
  text cap, the age refusal, and the expectation on a reopened case (that one was the test's own mistake: a reopened case is
  a new row and the refused one stays).
- After the fix, the unit suite passed locally, 1266/1266. The integration suite is left to CI (that machine has no local
  stack).

## Not in this change (the owner's texts, in «النصوص»)

- `urf_no_guardian`, the first refusal, does not say the rule («نعتذر لحضرتك، دي سياسة المكتب في عقود الجواز العرفي»).
  Proposed: «نعتذر لحضرتك، المكتب ما بيعملش العقد العرفي لو دي أول جوازة للزوجة ومفيش وليّ موافق معاها (الأب أو الأخ البالغ أو
  العم)، أيًّا كان سنها.»
- `urf_guardian_needed` starts with «أيوه», which reads as agreeing with «مش هي وصية على نفسها؟». Proposed: «لو دي أول جوازة
  للزوجة، لازم يكون معاها وليّ موافق: الأب أو الأخ أو العم، حتى لو سنها فوق الـ 30.»

## Still open

- Conversation 660's second case is still open at the guardian question. The conversation is with the office (`human_handoff`),
  so Hazem is quiet. It is abandoned after 3 quiet days (1.63), or goes on if Hazem gets the client back and he answers.
- «امتي» right after «هوصّله للمكتب» got the welcome and the menu (`my_status` with nothing to tell). It should say when the
  office answers. Not changed here.
