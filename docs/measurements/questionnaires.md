# Questionnaire workbench: finding the controls that answer a question

Measured 2026-12-23 by `QuestionnaireTests.The_nearest_controls_answer_the_labelled_questions_and_nothing_answers_the_others` (prints `MEASURED` lines).

**What was measured.** `PassageIndex.Search` over the 46 controls of docs/compliance/controls.yaml (not the company's policies, which
vary): given a questionnaire question, is the control that rightly answers it the first one found, or among the first three? Not
measured: the model's wording of the answer, nor anything on a real customer's questionnaire. The lookup is words only (stems,
rarity weights, a title bonus, a handful of aliases such as multi-factor for two-factor); the embedder is not used.

**The sets.** Hand-written by the author of the lookup, in the style of CAIQ and SIG questions, each labelled with the control(s)
that answer it.

| | First | In the first three |
|---|---|---|
| 20 questions the lookup was tuned on (aliases and the title bonus were added while reading its misses) | 18 | 18 |
| 8 questions written afterwards and not tuned on | 8 | 8 |
| 4 questions nothing covers (catering, head count, logo, airline): something found | 0 of 4 | |

Misses of the first set: "Can logs be forwarded to the customer's SIEM?" finds nothing (LOG-04 says "sent on to the company's
SIEM"); "Do you keep audit logs of user activity and administrator actions?" finds LOG-03 before LOG-01.

**How to read it.** Eight held-out questions is small: 8/8 says the approach works on questions worded like the controls, not that
it will on every customer's wording. The cost of a miss is small by design: a question with no passage is left empty for a person,
and every drafted answer is read and approved by one.

## The embedder as a lookup (measured 2026-12-24)

`tools/questionnaire-embedder.py` against the stack's own embedder (nomic-embed-text v1.5, `embed` container), same 28 questions plus
14 that nothing answers; full report in `questionnaire-embedder.md`. Run: `EMBED_URL=http://<embed>:8080 EMBED_MODEL=nomic-embed-text python3 tools/questionnaire-embedder.py`.

| | First | In three | Held-out first | Questions nothing answers: found |
|---|---|---|---|---|
| Words (PassageIndex) | 26/28 | 26/28 | 8/8 | 0/4 |
| Embedder, cut 0.65 (lowest with no false find) | 23/28 | 25/28 | 5/8 | 0/14 |

The embedder is worse than the words at putting the right control first (its misses: leavers, log retention, availability, AI
isolation), and its gate is thin: the best score among questions nothing answers is 0.646 (catering), so the cut-off sits at 0.65
with no margin, on only 14 such questions. Its one gain over the words is the SIEM question (LOG-04), which the words miss.

**Decision: not wired in.** One question in 28 does not pay for a second, fragile gate, and a false find costs a person's attention
on a wrong suggestion. Revisit if real customer questionnaires show many misses of the words lookup; then use the embedder only
when the words find nothing, with a cut-off of at least 0.67, and measure on those questions first.
