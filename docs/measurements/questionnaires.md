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

## Measuring the embedder (not done yet)

`tools/questionnaire-embedder.py` runs the same questions through the real embedder and sweeps a similarity cut-off (needs the
embed module, so it runs on the stack's host): `EMBED_URL=http://embed:8080 EMBED_MODEL=<name> python3 tools/questionnaire-embedder.py --out docs/measurements/questionnaire-embedder.md`.
The questions are in `docs/measurements/questionnaire-questions.json` (the sets above, plus 10 more that nothing answers, for the threshold).
`--fake` checks the script without an embedder. Its output names the lowest cut-off with no false finds; that is the number to set.

