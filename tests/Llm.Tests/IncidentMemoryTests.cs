// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Api.IncidentMemory;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Llm.Tests;

/// <summary>
/// OpsIncident memory: an incident is its person's own, similar ones are found from an alert's words, a postmortem is drafted for a
/// person to sign (and is a draft until then), and only a signed one is shared with the company by someone who keeps company knowledge.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class IncidentMemoryTests(AppFixture app, ITestOutputHelper output)
{
    private Task<TestBrowser> AdminAsync() => new TestBrowser(app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);

    private async Task<(Guid Id, TestBrowser Browser)> PersonAsync(TestBrowser admin, string name)
    {
        var user = "in" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = user, email = $"{user}@example.test", displayName = name }));
        return (made.GetProperty("id").GetGuid(), await new TestBrowser(app.Factory).SignedInAsync(user, made.GetProperty("password").GetString()!));
    }

    private static async Task<List<JsonElement>> ListAsync(TestBrowser b, bool mineOnly = true) =>
        [.. (await b.JsonAsync(await b.GetAsync("/api/incidents"))).GetProperty("incidents").EnumerateArray().Where(d => !mineOnly || d.GetProperty("mine").GetBoolean())];

    [Fact]
    [Trait("Control", "DAT-11")]
    public async Task An_incident_stays_its_persons_gets_a_drafted_postmortem_they_sign_and_only_then_can_the_company_read_it()
    {
        var admin = await AdminAsync();
        var (_, ana) = await PersonAsync(admin, "Ana");
        var (_, ben) = await PersonAsync(admin, "Ben");

        await StatusAssert.Is(HttpStatusCode.BadRequest, await ana.PostAsync("/api/incidents", new { title = " " }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await ana.PostAsync("/api/incidents", new { title = "x", severity = "sev9" }));
        var made = await ana.JsonAsync(await ana.PostAsync("/api/incidents", new
        {
            title = "Checkout timeouts",
            severity = "sev2",
            services = "checkout, payments",
            symptoms = "HighLatency alert on checkout: p99 above 8 seconds, payment provider timeouts",
            cause = "The connection pool to the payments database was exhausted after a deploy raised the worker count",
            fix = "Rolled back the deploy and raised the pool size",
        }));
        var id = made.GetProperty("id").GetGuid();
        Assert.Equal(("open", "person", "none"), (made.GetProperty("status").GetString(), made.GetProperty("scope").GetString(), made.GetProperty("postmortemState").GetString()));
        Assert.Empty(await ListAsync(ben));

        // Signing needs a draft, and a resolved incident.
        await StatusAssert.Is(HttpStatusCode.Conflict, await ana.PostAsync($"/api/incidents/{id}/postmortem/sign"));
        var drafted = await ana.JsonAsync(await ana.PostAsync($"/api/incidents/{id}/postmortem/draft"));
        Assert.Equal("draft", drafted.GetProperty("postmortemState").GetString());
        Assert.Contains("Checkout timeouts", drafted.GetProperty("postmortem").GetString(), StringComparison.Ordinal);
        Assert.Contains("connection pool", drafted.GetProperty("postmortem").GetString(), StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.NotFound, await ben.PostAsync($"/api/incidents/{id}/postmortem/draft"));
        await StatusAssert.Is(HttpStatusCode.Conflict, await ana.PostAsync($"/api/incidents/{id}/postmortem/sign"));
        await StatusAssert.Is(HttpStatusCode.OK, await ana.PutAsync($"/api/incidents/{id}", new { status = "resolved" }));
        await StatusAssert.Is(HttpStatusCode.OK, await ana.PutAsync($"/api/incidents/{id}/postmortem", new { text = drafted.GetProperty("postmortem").GetString() + "\n\n## Action items\n- Alert on pool saturation" }));
        // A draft cannot be shared.
        await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.PostAsync($"/api/incidents/{id}/share"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.PostAsync($"/api/incidents/{id}/share"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await ben.PostAsync($"/api/incidents/{id}/postmortem/sign"));
        var signed = await ana.JsonAsync(await ana.PostAsync($"/api/incidents/{id}/postmortem/sign"));
        Assert.Equal("signed", signed.GetProperty("postmortemState").GetString());
        // A signed postmortem is not changed behind the signature.
        await StatusAssert.Is(HttpStatusCode.Conflict, await ana.PutAsync($"/api/incidents/{id}", new { cause = "Something else" }));
        await StatusAssert.Is(HttpStatusCode.Conflict, await ana.PutAsync($"/api/incidents/{id}/postmortem", new { text = "Rewritten" }));

        // Only someone who keeps company knowledge shares it, and then the others read it (marked as the company's).
        await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.PostAsync($"/api/incidents/{id}/share"));
        Assert.Empty(await ListAsync(ben, mineOnly: false));
        var adminOwn = await admin.JsonAsync(await admin.PostAsync("/api/incidents", new { title = "Search index stale", status = "resolved", cause = "The indexer paused after a disk alert" }));
        var adminIncident = adminOwn.GetProperty("id").GetGuid();
        await admin.PostAsync($"/api/incidents/{adminIncident}/postmortem/draft");
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync($"/api/incidents/{adminIncident}/postmortem/sign"));
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync($"/api/incidents/{adminIncident}/share"));
        var seen = Assert.Single(await ListAsync(ben, mineOnly: false), d => d.GetProperty("title").GetString() == "Search index stale");
        Assert.Equal(("company", false, "signed"), (seen.GetProperty("scope").GetString(), seen.GetProperty("mine").GetBoolean(), seen.GetProperty("postmortemState").GetString()));
        Assert.DoesNotContain(await ListAsync(ben, mineOnly: false), d => d.GetProperty("title").GetString() == "Checkout timeouts");

        // Reopening takes the signature back; the incident can be changed again.
        var reopened = await ana.JsonAsync(await ana.PostAsync($"/api/incidents/{id}/postmortem/reopen"));
        Assert.Equal("draft", reopened.GetProperty("postmortemState").GetString());
        await StatusAssert.Is(HttpStatusCode.OK, await ana.PutAsync($"/api/incidents/{id}", new { fix = "Rolled back the deploy" }));

        // A similar incident is found from an alert's words, by what only the person may read.
        var similar = await ana.JsonAsync(await ana.PostAsync("/api/incidents/similar", new { text = "ALERT HighLatency checkout p99 8s, payments database connection pool exhausted" }));
        Assert.Equal("Checkout timeouts", similar.GetProperty("similar")[0].GetProperty("title").GetString());
        var benSees = await ben.JsonAsync(await ben.PostAsync("/api/incidents/similar", new { text = "ALERT HighLatency checkout p99 8s, payments database connection pool exhausted" }));
        Assert.DoesNotContain(benSees.GetProperty("similar").EnumerateArray(), d => d.GetProperty("title").GetString() == "Checkout timeouts");
    }

    /// <summary>The hand-labelled set: each alert or ticket and the incident it should bring back first. A sanity check of the lookup, not a benchmark.</summary>
    private static readonly (string Title, string Services, string Symptoms, string Cause, string Fix)[] Past =
    [
        ("Checkout timeouts", "checkout, payments", "HighLatency alert, p99 above 8 seconds on checkout", "payments database connection pool exhausted", "raised the pool size"),
        ("Login failures after certificate renewal", "auth, gateway", "Users cannot sign in, TLS handshake errors from the identity provider", "expired intermediate certificate on the gateway", "installed the renewed chain"),
        ("Search results stale", "search, indexer", "New documents never appear in search, indexer lag alert", "indexer paused after the disk filled up", "freed disk and restarted the indexer"),
        ("Nightly backup failed", "backup, storage", "BackupJobFailed alert, object storage returns 403", "rotated storage credentials were not updated in the job", "updated the job's credentials"),
        ("Video calls dropped", "calls, turn", "Participants disconnected after thirty seconds, ICE failures", "TURN server ran out of relay ports", "widened the relay port range"),
        ("GPU out of memory on chat", "inference, gpu", "Chat requests fail with CUDA out of memory, queue grows", "a long context request pinned the KV cache", "limited the context per user and restarted the engine"),
        ("Email notifications delayed", "notifications, smtp", "Mails arrive hours late, outbound queue growing", "the SMTP relay throttled the sender after a spam flag", "moved to a second relay and cleaned the list"),
        ("Dashboard shows wrong totals", "reports, etl", "Totals differ from the ledger, ETL job warning", "a timezone change double counted the day boundary", "fixed the boundary and reran the ETL"),
    ];

    private static readonly (string Query, string Expected)[] Labelled =
    [
        ("ALERT HighLatency checkout p99 9s payment timeouts", "Checkout timeouts"),
        ("Ticket: customers can't pay, database connections maxed out on the payments db", "Checkout timeouts"),
        ("Users report they cannot log in, TLS handshake failed with identity provider", "Login failures after certificate renewal"),
        ("ALERT gateway certificate expires today, auth errors", "Login failures after certificate renewal"),
        ("Documents added yesterday are missing from search, indexer lag", "Search results stale"),
        ("Indexer stopped, disk full on the search node", "Search results stale"),
        ("BackupJobFailed: storage returned 403 forbidden for the nightly job", "Nightly backup failed"),
        ("Ticket: no backup last night, credentials rotated recently", "Nightly backup failed"),
        ("People get disconnected from calls after 30 seconds, ICE failed", "Video calls dropped"),
        ("TURN relay ports exhausted, participants cannot connect", "Video calls dropped"),
        ("CUDA out of memory errors in chat, request queue growing", "GPU out of memory on chat"),
        ("Inference engine out of memory after a very long context", "GPU out of memory on chat"),
        ("Customers say emails arrive hours late, the outbound queue keeps growing", "Email notifications delayed"),
        ("SMTP relay is throttling us, notifications delayed", "Email notifications delayed"),
        ("Report totals do not match the ledger, ETL warning about the day boundary", "Dashboard shows wrong totals"),
        ("Dashboard numbers double counted around midnight after the timezone change", "Dashboard shows wrong totals"),
    ];

    [Fact]
    public async Task Similar_incidents_are_found_from_an_alerts_or_a_tickets_words()
    {
        var admin = await AdminAsync();
        var (id, _) = await PersonAsync(admin, "Iris");
        using var scope = app.Factory.Services.CreateScope();
        var me = (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByIdAsync(id.ToString()))!;
        var log = scope.ServiceProvider.GetRequiredService<IncidentLog>();
        foreach (var (title, services, symptoms, cause, fix) in Past)
        {
            var (made, problem) = await log.LogAsync(me, new IncidentFacts(title, null, "resolved", services, symptoms, cause, fix, null, null, null, null, null), CancellationToken.None);
            Assert.True(made is not null, problem);
        }

        var (at1, at3) = (0, 0);
        foreach (var (query, expected) in Labelled)
        {
            var found = await log.SimilarAsync(me, query, 3, null, CancellationToken.None);
            at1 += found.Count > 0 && found[0].Title == expected ? 1 : 0;
            at3 += found.Any(f => f.Title == expected) ? 1 : 0;
            if (found.Count == 0 || found[0].Title != expected)
            {
                output.WriteLine($"MISS: \"{query}\" wanted \"{expected}\", got [{string.Join("; ", found.Select(f => f.Title))}]");
            }
        }
        output.WriteLine($"MEASURED incident lookup (words only, no embedder): precision@1 {at1}/{Labelled.Length}, precision@3 {at3}/{Labelled.Length}");
        Assert.True(at1 >= Labelled.Length - 2, $"precision@1 was {at1}/{Labelled.Length}");
        Assert.True(at3 >= Labelled.Length - 1, $"precision@3 was {at3}/{Labelled.Length}");
        // Nothing alike is nothing.
        Assert.Empty(await log.SimilarAsync(me, "zebra giraffe savanna", 3, null, CancellationToken.None));
    }
}
