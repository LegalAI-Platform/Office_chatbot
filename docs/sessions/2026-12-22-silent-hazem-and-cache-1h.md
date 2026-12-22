# 2026-12-22 — Why Hazem went quiet (Meta's payment block, then OpenRouter's credits), back to Anthropic directly, the classifier's cache for an hour

One session with the owner («هو البوت واقف ليه مش بيرد»). Everything was read on the server over SSH as `office`, with a
temporary key (see «Pending»). No client's number or words are in this file.

## What happened

| When | What | Seen as |
|---|---|---|
| 2026-12-14 → 12-21 14:27 | Meta refused the sends with **131042 «Business eligibility payment issue»** (229 failures; from 12-17 to 12-20 not one message went out: 184 failed, 0 delivered). Back at 12-21 15:14. Hazem received, understood and answered as usual: only Meta's side was blocked. | 74 clients had a send refused; 68 of them got nothing afterwards |
| 2026-12-18 → 12-20 | Every classification also failed fast (`fallback_reason = error`, 100–300 ms), hidden behind Meta's block. Most likely the same cause as 12-22 (not checked). | invisible |
| 2026-12-22 13:04 | Two `500`s: `generated_replies_text_check` (a written reply over 300 characters). n8n retried and the reply went about 2 minutes later. **Not fixed** (below). | a late reply |
| 2026-12-22 14:15 | **OpenRouter's credits ran out**: the account at −$0.05 of $20, the key at $0.43 of its own $18 limit. Every classification (Opus 5.5, then the gpt-4.1-mini fallback, same key) failed; the writer (Haiku, cheaper) still went through. 15 turns got «unclear» or the welcome. | «Hazem answers wrong» |
| 2026-12-22 ~17:47 | Switched to Anthropic directly with a first new key. Anthropic listed the models with it (200) but refused every message: **403 `permission_error`** «This organization can't receive replies from Claude right now» (the identity check of 2026-12-09 again). | no change for clients |
| 2026-12-22 18:09 | A second new key: Opus and Haiku answered, the api restarted healthy, `classify-eval` 1/1 on Opus. The first real turn after it (18:25) was understood (`tell_problem`, 0.93) and its reply read. | Hazem understands again |

Nothing alerted anyone: the monitoring watches containers, the api, n8n and the databases, not whether Meta accepts the sends
or whether the AI answers. The owner said «not now» to an alert for both.

## On the server

- `.env`: `HAZEM_ANTHROPIC_API_KEY` is an Anthropic key (typed by the owner, never shown), `ANTHROPIC_BASE_URL=https://api.anthropic.com`,
  `ANTHROPIC_MODEL=claude-opus-5-5`. Two backups `.env.bak-20261222-…` hold the previous OpenRouter key.
- `hazem.settings ai.writer_model` = `claude-haiku-5-5` (was `anthropic/claude-haiku-5.5`).
- **Still on OpenRouter, which has no credits:** the fallback (`OPENAI_*`, `openai/gpt-4.1-mini`) and the voice-note transcripts
  (`app.settings ai.openai_base_url`, `ai.transcription_model`, n8n's `openai-transcription`). Voice notes are not transcribed
  until OpenRouter has credits or n8n gets an OpenAI key; the staff can still play them in Chatwoot.
- Scripts in `/home/office`: `set-claude-key.sh` checks a new Anthropic key with a real message to Opus and to Haiku before it
  changes anything (use this one). `set-claude-direct.sh` checked the model list only, which passes for a blocked organization:
  do not use it.

## This branch: the classifier's prompt cached for an hour

- The prompt (about 18,500 tokens) is the same for every client, so any message keeps it warm for the next. With five minutes,
  131 of the 349 classifications of 2026-12-09…22 wrote it again. The cache still saved 45% ($15.60 instead of $28.50).
- `AnthropicIntentClassifier.SystemPrompt`: `cache_control` `{"type":"ephemeral","ttl":"1h"}` (Anthropic SDK 12.57.0, `Ttl.Ttl1h`).
- An hour's write costs twice the input. Replayed on the same 349 calls: about **25% less** if a read keeps the hour going (as it
  does for five minutes), about **6% less** if only a write starts it (Anthropic's page says it for five minutes only).
- The cost report: `TokenUsage.CacheWrite1h` (from `usage.cache_creation.ephemeral_1h_input_tokens`) is priced at twice the input
  (`AiPrices.OneHourWriteTimesInput`); a usage without the split counts as five minutes and never fails the call.
- The writer, the reviewer, the case writer and the simplifier (Haiku, 3% of the cost) keep five minutes.
- Tests: `ClassifierCacheTests` (5). The unit suite passed locally, 1233/1233. The integration suite was left to CI (that
  machine has no local stack).
- `quality-eval` not run: the request is the same, only the cache's lifetime changes. Before the deploy, the owner's call.
- DECISIONS 1.58 lists the cache write at 125% of the input; the next DECISIONS version can add «and 200% for an hour».

## Costs (the server's `hazem.ai_usage`)

From 2026-12-09 (OpenRouter) to 12-22: $15.94 for 400 turns, about $0.04 a turn and $1.24 a day; the classifier is 97% of it.
The OpenRouter key's own usage was $17.57 and the account's $20.05: about $4 went to other uses (tests, another key).

## Pending

1. Anthropic Console → Billing: credits and auto-reload, so the key never runs dry like OpenRouter's.
2. Voice notes: OpenRouter credits, or an OpenAI key in n8n's `openai-transcription`.
3. The 68 clients of Meta's block: the follow-up template from Chatwoot (`office_follow_up` and `office_follow_up_noname`
   became `APPROVED` on 2026-12-22).
4. A written reply over 300 characters fails the turn (`generated_replies_text_check`, `hazem.generated_replies.text`): fall
   back to the approved text instead.
5. An alert when Meta refuses sends or the AI falls back (`fallback_reason = error`) several times in a row.
6. Remove the temporary SSH key: `sed -i '/claude-diag$/d' /home/office/.ssh/authorized_keys`; delete `.env.bak-*` when
   nobody needs the OpenRouter key.
7. After this branch is deployed: compare the classifier's cost per turn in «التقارير ← تكلفة المحادثات» with $0.04.
