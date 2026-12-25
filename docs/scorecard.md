# The scorecard and skills

The scorecard says how using AI is going, week by week. Skills say what each
person has practised. Both are worked out from what Arena already holds.

**People are scored.** Every account that is not disabled has a score and
skills, from its own use. Everyone sees everyone's name, score and level on
the **Leaderboard** (unless your admins keep the leaderboard to themselves).
Your own page says what is counted and what moved it. Tell your people before
you rely on it, and check what your law and your works council require.

## Reading it

**Admin → Scorecard.** It needs the right to see the scorecard.

There are five domains: adoption, delivery, people, platform, and quality and
safety. Each has a few KPIs. A KPI scores 0 at its **floor** and 100 at its
**target**, straight in between. When less is better, the floor is above the
target.

- A domain's score is the weighted average of its KPIs **that have a
  number**.
- The whole score is the weighted average of the domains that have one.
- What could not be measured is left out. It is never counted as zero, and
  never guessed. The page says how much was measured.
- **On track** from 75, **at risk** from 50, **off track** below. An admin
  can change both.

Two things mark quality and safety, and the whole, off track whatever the
numbers say:

- a critical incident open in the week;
- a critical task failed in a model's latest guardrail benchmark
  ([benchmarks](benchmarks.md)).

Filter by week, by the whole company or a group, and by domain. **This week so
far** shows the week under way; it is not kept. **What to do** lists the
numbers behind their target, worst first.

## Taking it with you

**Slides** and **Workbook**, over a measured week, for the company or the group
shown. The week under way is not kept, so it is not exported.

- **Slides** (PowerPoint): the score, gates, domains, the trend, every KPI with
  where its number comes from, what to do, and how it is scored.
- **Workbook** (Excel): the same numbers. The scores and bands are formulas
  over that week's values, floors, targets, weights and thresholds, so you can
  check them, or change a number and see what it does. Changing the file
  changes nothing in Arena.

Neither names a person's score. Both carry the export label and mark
(**Settings → Exports**), and each export is recorded. A typed number says who
typed it.

## Where each number comes from

| Domain | KPI | From |
| --- | --- | --- |
| Adoption | People active, days used, ways used | the request ledger: chat, API, studio and media. The app's own requests (titles, safeguards, benchmarks) do not count |
| Adoption | Work in projects | the share of those requests that count to a project |
| Delivery | Tasks on time, overdue, blocked | projects' tasks and their due dates |
| Delivery | Projects within budget | projects' monthly budgets and the ledger |
| People | Pulse: satisfied, helped my work, answered | the weekly pulse |
| People | Feedback answered | feedback sent in the last four weeks |
| People | AI training done | typed or imported |
| Platform | Requests answered, first words | the request ledger |
| Platform | Services up, GPUs in use | monitoring (Prometheus) |
| Platform | Users a model carries | each model's latest load test of four weeks: the users it carried within the limits the test was started with |
| Quality and safety | Answers rated good | thumbs on answers; at least 5 ratings |
| Quality and safety | Benchmark score, guardrail tests | each model's latest benchmark runs of four weeks |
| Quality and safety | Serious incidents | the incident register |

Accounts that are disabled, or whose processing is restricted, are left out of
every number about people.

## Weeks

A week runs Monday to Sunday (UTC). It is measured soon after it ends, once,
and kept: the numbers, floors, targets, weights and bands of that day. A later
change to a target does not rewrite the past.

**Measure last week** measures it now if it has not been. Only the last
finished week can be measured, because some numbers (tasks blocked or overdue)
are as things stand.

## Settings

**Admin → Scorecard → Settings.** It needs the right to manage the scorecard.

- Change a KPI's floor, target or weight, or leave it out.
- Add KPIs of your own. Their numbers are typed or imported.
- Set the bands, each domain's weight, and the groups scored on their own.
  Groups stand for your departments or teams. A group has the numbers that can
  be said of its members; platform and company-wide numbers are the company's.
- Type a number, or import lines of `week,group,kpi,value`:

```csv
week,group,kpi,value
2026-11-30,,training_done,45
2026-11-30,Support,training_done,70
```

The week is its Monday, the group is its name (empty for the company). If one
line is wrong, nothing is imported. A number Arena measures cannot be typed
over. Every change is in the audit log.

## The weekly pulse

Two questions, answered once a week on **Your account**, from 1 to 5:

- Are you satisfied with Arena?
- Did it help you get work done?

Only totals are shown, and only when at least 3 people answered. Answering is
never required.

## Skills

**Your account → Your skills** shows your score, level, each skill, what moved
since last week, your history, and what would move each skill next.

| Skill | Shown by |
| --- | --- |
| Working with the assistant | chats |
| Programming with AI | Code Arena and the API, code reviews and fixes, running code |
| Research | web search, company knowledge and code search |
| Data analysis | questions to data sources |
| Writing and presenting | the canvas, decks |
| Pictures, video and sound | media made |
| Automation | workflows, skills and assistants made |
| Teamwork | meetings, project tasks finished |
| Judging answers | blind comparisons, ratings |

The rules reward different work on different days, not volume:

- Only the last 90 days count.
- A day with a skill is 1 point. Each further different thing that day adds a
  quarter, up to 4 things. Asking the same thing a hundred times adds nothing
  past that.
- What you only say of yourself (a task you tick, a rating you give) counts
  half.
- A skill's score is 100 at 30 points. Your score is the average of your 5
  best skills, so one strong skill alone does not make a high score.
- Levels: Starting, Regular (20), Practised (40), Advanced (60), Expert (80).

An admin can change these numbers, the levels, and which skills count.

**What a score is not.** It counts use of Arena, not the quality of anyone's
work. Someone who does their job well elsewhere scores low. Do not use it
alone to judge a person.

Each week's skills are kept. If processing of your data is restricted, you are
not scored or listed. A data request's erasure removes your weeks and pulse
answers.
