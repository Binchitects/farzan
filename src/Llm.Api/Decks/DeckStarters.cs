// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api.Decks;

/// <summary>A built-in starter: an outline with [the words to replace] in brackets, in the deck maker's own outline syntax.</summary>
public sealed record BuiltInStarter(string Id, string Name, string Category, string Description, string Outline);

/// <summary>
/// Starters that come with the product: the decks people make most, each laid out (layouts, order, animations, transitions)
/// so a deck begins as a real talk, not an empty page. Used as they are, or written for a topic by the model on their structure.
/// </summary>
public static class DeckStarters
{
    public static IReadOnlyList<BuiltInStarter> All { get; } =
    [
        new("builtin:quarterly", "Quarterly review", "Business", "Results, figures, what went well and badly, the next quarter.", """
            Title: [Team] quarterly review

            # [Team] quarterly review
            [Quarter and year]
            Transition: fade

            ## Agenda {agenda}
            1. **Results** — what we set out to do and did
            2. **Figures** — the numbers that matter
            3. **Lessons** — what went well and what did not
            4. **Next quarter** — goals and asks

            ## The quarter in numbers {stats}
            1. [00%] **[Goal reached]** — [what it counts]
            2. [00] **[Count]** — [what it counts]
            3. [$0M] **[Money]** — [what it counts]
            Animation: zoom, items

            ## What went well, what did not {comparison}
            ### Went well
            - [A win]
            - [A win]
            ### Did not
            - [A miss and why]
            - [A miss and why]
            Transition: push

            ## Next quarter {process}
            1. **[Goal one]** — [how, by when]
            2. **[Goal two]** — [how, by when]
            3. **[Goal three]** — [how, by when]

            ## Thank you {closing}
            Subtitle: [Questions, and what we need from you]
            """),
        new("builtin:kickoff", "Project kickoff", "Projects", "Why, what, who, when and how it will be run.", """
            Title: [Project] kickoff

            # [Project] kickoff
            [Owner, date]
            Transition: fade

            ## Why we are doing this {bullets}
            - [The problem, in a sentence]
            - [Who it hurts, and how much]
            - [What done looks like]
            Animation: fade, items

            ## Scope {comparison}
            ### In scope
            - [A thing we will do]
            - [A thing we will do]
            ### Out of scope
            - [A thing we will not do]
            - [A thing we will not do]

            ## Timeline {timeline}
            1. **[Date]** — [Milestone]
            2. **[Date]** — [Milestone]
            3. **[Date]** — [Milestone]
            4. **[Date]** — [Launch]

            ## Who does what {table}
            | Role | Name | Owns |
            | --- | --- | --- |
            | Sponsor | [Name] | [Decisions] |
            | Lead | [Name] | [Delivery] |
            | [Role] | [Name] | [Area] |

            ## Risks {cards}
            1. **[Risk one]** — [What we do about it]
            2. **[Risk two]** — [What we do about it]
            3. **[Risk three]** — [What we do about it]

            ## How we will work {bullets}
            - [Meeting rhythm]
            - [Where decisions are written down]
            - [How to raise a problem]

            ## Let's begin {closing}
            Subtitle: [First step, who, by when]
            """),
        new("builtin:launch", "Product launch", "Marketing", "The problem, the product, how it works, the numbers, the plan.", """
            Title: [Product] launch

            # Introducing [Product]
            [One line that says what it does for people]
            Transition: zoom

            ## The problem {bullets}
            - [What people struggle with today]
            - [What it costs them]
            Animation: wipe, items

            ## Meet [Product] {picture}
            ![The product in use, in the hands of the person it is for]()
            Subtitle: [One line caption]

            ## How it works {process}
            1. **[Step one]** — [What the person does]
            2. **[Step two]** — [What happens]
            3. **[Step three]** — [What they get]

            ## What people get {cards}
            1. **[Benefit]** — [In a sentence]
            2. **[Benefit]** — [In a sentence]
            3. **[Benefit]** — [In a sentence]

            ## What early users say {quote}
            > [What a customer said, in their words]
            — [Name, company]

            ## Launch plan {timeline}
            1. **[Date]** — [Announcement]
            2. **[Date]** — [Availability]
            3. **[Date]** — [First review]

            ## Try it {closing}
            Subtitle: [Where to start]
            """),
        new("builtin:pitch", "Pitch", "Business", "A short pitch to win a decision: problem, answer, proof, ask.", """
            Title: [Idea] pitch

            # [Idea]
            [Your name and role]
            Transition: fade

            ## The problem {bullets}
            - [A problem people have]
            - [How big it is]

            ## Our answer {bullets}
            - [What we propose]
            - [Why it works]
            Animation: fly, items

            ## The proof {stats}
            1. [00%] **[A result]** — [Where it comes from]
            2. [00] **[A result]** — [Where it comes from]
            Transition: push

            ## Options {comparison}
            ### Do nothing
            - [What it costs]
            ### Our answer
            - [What it costs, and what it returns]

            ## The ask {bullets}
            - [What we need: money, people, a decision]
            - [By when]

            ## Thank you {closing}
            Subtitle: [Contact]
            """),
        new("builtin:status", "Status update", "Projects", "Where it stands: done, doing, blocked, next.", """
            Title: [Project] status

            # [Project] status
            [Date]

            ## At a glance {stats}
            1. [00%] **Complete** — [of the plan]
            2. [00] **Open issues** — [of which blocked]
            3. [On time] **Schedule** — [or how late]

            ## Done and next {two}
            ### Done since the last update
            - [Done]
            - [Done]
            ### Next
            - [Next]
            - [Next]

            ## Blocked, and what we need {cards}
            1. **[Blocker]** — [Who can clear it, by when]
            2. **[Blocker]** — [Who can clear it, by when]

            ## Questions {closing}
            Subtitle: [Contact]
            """),
        new("builtin:training", "Training session", "People", "A lesson: goals, steps, an example, a quiz, a summary.", """
            Title: [Topic] training

            # [Topic]
            [Trainer, date]
            Transition: fade

            ## What you will learn {bullets}
            - [Skill one]
            - [Skill two]
            - [Skill three]
            Animation: fade, items

            ## The idea {bullets}
            - [The idea in a sentence]
            - [Why it matters]

            ## How to do it {process}
            1. **[Step one]** — [What to do]
            2. **[Step two]** — [What to do]
            3. **[Step three]** — [What to do]

            ## An example {two}
            ### Do
            - [A good example]
            ### Do not
            - [A common mistake]

            ## Check yourself {cards}
            1. **[Question one]** — [Answer]
            2. **[Question two]** — [Answer]

            ## What to remember {bullets}
            - [Takeaway]
            - [Takeaway]
            - [Takeaway]

            ## Thank you {closing}
            Subtitle: [Where to learn more]
            """),
        new("builtin:proposal", "Proposal", "Business", "A plan for a client or a boss: need, plan, price, next steps.", """
            Title: [Proposal]

            # [Proposal]
            [For whom, from whom, date]
            Transition: fade

            ## What we understood {bullets}
            - [Their need]
            - [Their constraint]

            ## What we propose {process}
            1. **[Phase one]** — [What, when]
            2. **[Phase two]** — [What, when]
            3. **[Phase three]** — [What, when]

            ## What it costs {table}
            | Item | What it covers | Price |
            | --- | --- | --- |
            | [Item] | [Scope] | [Price] |
            | [Item] | [Scope] | [Price] |

            ## Why us {cards}
            1. **[Strength]** — [Proof]
            2. **[Strength]** — [Proof]
            3. **[Strength]** — [Proof]

            ## Next steps {timeline}
            1. **[Date]** — [Decision]
            2. **[Date]** — [Start]

            ## Thank you {closing}
            Subtitle: [Contact]
            """),
        new("builtin:retro", "Retrospective", "Projects", "What went well, what did not, what we change.", """
            Title: [Project] retrospective

            # [Project] retrospective
            [Team, date]

            ## What went well {bullets}
            - [A thing to keep doing]
            - [A thing to keep doing]

            ## What did not {bullets}
            - [A thing that hurt]
            - [A thing that hurt]

            ## What we learned {quote}
            > [The one lesson, in a sentence]
            — [Who said it]

            ## What we change {process}
            1. **[Change one]** — [Owner, by when]
            2. **[Change two]** — [Owner, by when]
            3. **[Change three]** — [Owner, by when]

            ## Thank you {closing}
            Subtitle: [Next retrospective]
            """),
    ];

    public static BuiltInStarter? Find(string id) => All.FirstOrDefault(s => s.Id == id);

    /// <summary>The outline of a built-in as written for the file (its indentation removed).</summary>
    public static string Clean(string outline) => outline.Replace("\r", "", StringComparison.Ordinal).Trim() + "\n";
}
