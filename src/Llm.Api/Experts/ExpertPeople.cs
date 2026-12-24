// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Knowledge;
using Llm.Core.Data;
using Llm.Core.Experts;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Experts;

/// <summary>
/// Who a name a source wrote is, here: a login or a display name matched to a person of the app (their sign-in name, which for
/// code is their GitLab username, their email, or their display name when it names one person only). Names that match no one, or
/// someone who opted out, were disabled or had processing restricted, are never listed.
/// </summary>
public static class ExpertPeople
{
    public static string Key(string name) => name.Trim().ToLowerInvariant();

    /// <summary>The people a person is known by in sources: sign-in name, email, display name (lower case).</summary>
    public static IEnumerable<string> Keys(AppUser u) =>
        new[] { u.UserName, u.Email, u.DisplayName }.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => Key(k!)).Distinct();

    /// <summary>Whom each name is, among those who may be listed; a name that is no one's, or more than one person's, is absent.</summary>
    public static async Task<Dictionary<string, AppUser>> MatchAsync(AppDbContext db, IReadOnlyCollection<string> names, CancellationToken ct)
    {
        var keys = names.Select(Key).Where(k => k.Length > 0).Distinct().ToList();
        if (keys.Count == 0)
        {
            return [];
        }
        // ToLower is meant here: the database lower-cases (EF cannot translate the invariant one).
#pragma warning disable CA1304, CA1311
        var users = await db.Users.AsNoTracking()
            .Where(u => !u.IsDisabled && u.ProcessingRestrictedAt == null && !db.ExpertOptOuts.Any(o => o.UserId == u.Id)
                && (keys.Contains(u.UserName!.ToLower()) || keys.Contains(u.Email!.ToLower()) || keys.Contains(u.DisplayName.ToLower())))
            .ToListAsync(ct);
#pragma warning restore CA1304, CA1311
        var found = new Dictionary<string, AppUser>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            // A sign-in name or an email is one person's; a display name only when it names one.
            var exact = users.Where(u => string.Equals(u.UserName, key, StringComparison.OrdinalIgnoreCase) || string.Equals(u.Email, key, StringComparison.OrdinalIgnoreCase)).ToList();
            var named = exact.Count > 0 ? exact : users.Where(u => string.Equals(u.DisplayName, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count == 1)
            {
                found[key] = named[0];
            }
        }
        return found;
    }

    /// <summary>The names of people who opted out (every key they are known by), so nothing is kept about them.</summary>
    public static async Task<HashSet<string>> OptedOutKeysAsync(AppDbContext db, CancellationToken ct) =>
        [.. (await db.Users.AsNoTracking().Where(u => db.ExpertOptOuts.Any(o => o.UserId == u.Id) || u.ProcessingRestrictedAt != null).ToListAsync(ct)).SelectMany(Keys)];

    /// <summary>Keeps the people a document names in place of what it had (those who opted out are left out).</summary>
    public static async Task ReplaceAsync(AppDbContext db, Guid document, IReadOnlyList<DocumentPerson> people, HashSet<string> optedOut, CancellationToken ct)
    {
        await db.ExpertSignals.Where(s => s.DocumentId == document).ExecuteDeleteAsync(ct);
        var kept = people.Where(p => !string.IsNullOrWhiteSpace(p.Name) && !optedOut.Contains(Key(p.Name))).DistinctBy(p => (Key(p.Name), p.Kind)).ToList();
        foreach (var p in kept)
        {
            db.ExpertSignals.Add(new ExpertSignal { DocumentId = document, Person = Key(p.Name).Length > 320 ? Key(p.Name)[..320] : Key(p.Name), Kind = p.Kind, At = p.At });
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Forgets what the finder kept about a person: the names they are known by, on every document.</summary>
    public static Task<int> ForgetAsync(AppDbContext db, AppUser person, CancellationToken ct)
    {
        var keys = Keys(person).ToList();
        return db.ExpertSignals.Where(s => keys.Contains(s.Person)).ExecuteDeleteAsync(ct);
    }
}
