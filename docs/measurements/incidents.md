# Incident memory: similar-incident lookup

Measured 2026-12-23 by `IncidentMemoryTests.Similar_incidents_are_found_from_an_alerts_or_a_tickets_words` (prints a `MEASURED` line).

**What was measured.** `IncidentLog.SimilarAsync` with **no embedder** (the test host has none), so the lookup read words: given the
words of an alert or a ticket, does the incident it should bring back come first? Not measured: lookup by meaning (when the
embedder answers the incidents' vectors are compared instead; it was not run here), nor anything on real incidents.

**The set.** Eight past incidents of an imagined company and sixteen alerts or tickets (two per incident), written and labelled
by hand by the author of the lookup, so it is a sanity check, not an independent evaluation. Do not read the numbers as a rate
on real data.

| | Of 16 |
|---|---|
| The labelled incident is first (words only) | 15 |
| The labelled incident is in the first three | 15 |

**The miss.** "Ticket: customers can't pay, database connections maxed out on the payments db" shares too few words with
"Checkout timeouts … payments database connection pool exhausted" and returns nothing: a ticket that says the same thing in
other words needs the embedder. Nothing alike ("zebra giraffe savanna") returns nothing, which the test also checks.
