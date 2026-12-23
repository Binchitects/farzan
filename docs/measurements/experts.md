# Expert finder: ranking precision

Measured 2026-12-23 by `ExpertRankingTests.The_ranking_names_the_labelled_expert_first_in_most_cases_and_beats_counting_signs`.

**What was measured.** The ranking only (`ExpertRanking.Rank`): given the signs a search found for a subject (code owner,
assignee, author, contributor, each with its nearness to the subject and its age), does it put the person who really knows the
subject first? Not measured: whether the searches find the right signs (that is the document and code search, measured
elsewhere), nor anything on real company data.

**The set.** Ten subjects of an imagined company, written and labelled by hand by the author of the ranking
(`Labelled` in the test). Several are hard on purpose: a prolific writer of loosely related notes beside the real owner, a
one-off recent assignee beside a long-time author, an owner who left long ago, a recent newcomer with real assignments.
It is small, and it was written after the weights were chosen, so it is a sanity check of the weighing, not an independent
evaluation. Do not read 10/10 as a rate on real data.

| | Of 10 |
|---|---|
| The labelled expert is first | 10 |
| The labelled expert is in the first three | 10 |
| Whoever has the most signs is the labelled expert (the plain way) | 9 |

**What would make it a real measure.** Real questions ("who knows about X") from the company, each answered by the person
who was in fact asked and who answered well, with the signs the finder found for it; run it again when such a set exists.
