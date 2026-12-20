// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;
using CoreIntel.Store;
using CoreIntel.Util;
using Microsoft.Data.Sqlite;

namespace CoreIntel.Packs;

/// <summary>
/// The links a pack's own pages make to each other, written as the <c>doc_links</c> table: a page that links another
/// ("link", from a relative or same-site Markdown link: sure) and a page that names a symbol another page defines
/// ("ref", from an exact, case-sensitive name that one page documents: likely). No model is asked and no text is
/// guessed at: every row is a thing the page says, so it can be shown with where it comes from.
/// The table is additive (the pack format version is unchanged); a pack without it answers "no links yet".
/// </summary>
public static class LinkBuilder
{
    public const int LinksVersion = 1;
    public const int MaxOutPerDoc = 24;
    public const string KindLink = "link", KindRef = "ref";

    const string Schema = """
        DROP TABLE IF EXISTS doc_links;
        CREATE TABLE doc_links (
          src INTEGER NOT NULL, dst INTEGER NOT NULL, kind TEXT NOT NULL, n INTEGER NOT NULL,
          PRIMARY KEY (src, dst, kind)
        ) WITHOUT ROWID;
        CREATE INDEX doc_links_dst ON doc_links(dst);
        """;

    // An identifier-like token: letters, digits and the joiners ids use, with an optional "(1)" enhancement suffix.
    static readonly Regex Token = new(@"[A-Za-z0-9_][A-Za-z0-9_.:+#/\-]*(?:\(\d+\))*", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    static readonly Regex MdLink = new(@"\]\(\s*<?([^)\s>#]+)(#[^)\s>]*)?[^)]*\)", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    static readonly string[] Suffixes = ["", ".md", ".html", ".mdx", ".rst", "/index.md", "/README.md"];

    /// <summary>A name distinctive enough to count as a mention: not an ordinary word.</summary>
    public static bool Distinctive(string name)
    {
        if (name.Length < 4 || name.Length > 120) return false;
        bool digit = false, joiner = false, lower = false, upperAfterLower = false, upper = false;
        char prev = ' ';
        foreach (var ch in name)
        {
            if (char.IsDigit(ch)) digit = true;
            else if (ch is '_' or '-' or ':' or '.' or '#' or '/' or '(') joiner = true;
            else if (char.IsLower(ch)) lower = true;
            else if (char.IsUpper(ch)) { upper = true; if (char.IsLower(prev)) upperAfterLower = true; }
            prev = ch;
        }
        if (digit || joiner || upperAfterLower) return true;
        return upper && !lower && name.Length >= 5; // INVALID, EAL, NULL-like words are screened by the fan-in cap below
    }

    /// <summary>Candidate names of a token: itself, without trailing punctuation, and without a "(n)" suffix.</summary>
    static IEnumerable<string> Variants(string token)
    {
        var t = token.TrimEnd('.', ':', '-', '/', '+', '#');
        if (t.Length == 0) yield break;
        yield return t;
        int p = t.IndexOf('(');
        if (p > 0) { yield return t[..p]; t = t[..p]; }
        // "AC-2.3" is also a sentence ending: AC-2.
        int dot = t.LastIndexOf('.');
        if (dot > 0 && dot == t.Length - 1) yield return t[..dot];
    }

    static string Normalize(string baseDir, string target)
    {
        var parts = new List<string>();
        var raw = target.StartsWith('/') ? target[1..] : baseDir.Length == 0 ? target : baseDir + "/" + target;
        foreach (var seg in raw.Split('/'))
        {
            if (seg is "" or ".") continue;
            if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(seg);
        }
        return string.Join('/', parts);
    }

    /// <summary>Write (replace) the pack's <c>doc_links</c> and its meta, in the connection's own transaction when it has one.</summary>
    public static (long Links, long Linked) Rebuild(SqliteConnection conn)
    {
        Sql.Script(conn, Schema);
        var ids = new Dictionary<long, int>();           // doc id -> slot
        var docIds = new List<long>();
        var pathToSlot = new Dictionary<string, int>(StringComparer.Ordinal);
        var urlToSlot = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in Sql.Query(conn, "SELECT id, path, url FROM docs ORDER BY id"))
        {
            int slot = docIds.Count;
            docIds.Add(r.Long("id")); ids[r.Long("id")] = slot;
            var path = r.Str("path");
            pathToSlot[path] = slot;
            foreach (var s in Suffixes) if (s.Length > 0 && path.EndsWith(s, StringComparison.Ordinal)) pathToSlot.TryAdd(path[..^s.Length], slot);
            // A URL two pages share (a standard's DOI, one publication for every clause) says neither of them.
            var url = r.StrOrNull("url");
            if (string.IsNullOrEmpty(url)) continue;
            foreach (var key in new[] { url, url.Split('#')[0] }.Distinct())
                if (!urlToSlot.TryAdd(key, slot) && urlToSlot[key] != slot) urlToSlot[key] = -1;
        }
        // name -> the one page that documents it; a name two pages document is ambiguous and not a link.
        var owner = new Dictionary<string, int>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in Sql.Query(conn, "SELECT name, doc_id FROM api_symbols WHERE doc_id IS NOT NULL"))
        {
            var name = r.Str("name");
            if (!Distinctive(name) || !ids.TryGetValue(r.Long("doc_id"), out var slot)) continue;
            if (owner.TryGetValue(name, out var have)) { if (have != slot) ambiguous.Add(name); }
            else owner[name] = slot;
        }
        foreach (var name in ambiguous) owner.Remove(name);

        var candidates = new List<(int[] Dst, int[] N, bool[] Link)>(docIds.Count);
        var fanIn = new int[docIds.Count];
        foreach (var r in Sql.Query(conn, "SELECT id, path, content FROM docs ORDER BY id"))
        {
            int self = ids[r.Long("id")];
            var path = r.Str("path");
            var dir = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            var text = PackStore.Decompress(r.Bytes("content"));
            var counts = new Dictionary<(int, bool), int>();
            foreach (Match m in MdLink.Matches(text))
            {
                var target = m.Groups[1].Value;
                int slot = -1;
                if (target.Contains("://"))
                {
                    // With its anchor first; without it only when the link had none or the anchored URL is no page's.
                    if (!urlToSlot.TryGetValue(target + m.Groups[2].Value, out slot) && !urlToSlot.TryGetValue(target, out slot)) slot = -1;
                }
                else
                {
                    var norm = Normalize(dir, Uri.UnescapeDataString(target));
                    foreach (var s in Suffixes) if (pathToSlot.TryGetValue(norm + s, out slot)) break; else slot = -1;
                }
                if (slot >= 0 && slot != self) counts[(slot, true)] = counts.GetValueOrDefault((slot, true)) + 1;
            }
            foreach (Match m in Token.Matches(text))
            {
                foreach (var v in Variants(m.Value))
                    if (owner.TryGetValue(v, out var slot))
                    {
                        if (slot != self) counts[(slot, false)] = counts.GetValueOrDefault((slot, false)) + 1;
                        break;
                    }
            }
            // A pair both linked and named is the link; keep links first, then the most-named, the rarest targets first.
            var rows = counts.Where(kv => kv.Key.Item2 || !counts.ContainsKey((kv.Key.Item1, true)))
                .Select(kv => (Dst: kv.Key.Item1, Link: kv.Key.Item2, N: kv.Value)).ToList();
            foreach (var row in rows) fanIn[row.Dst]++;
            candidates.Add((rows.Select(x => x.Dst).ToArray(), rows.Select(x => x.N).ToArray(), rows.Select(x => x.Link).ToArray()));
        }

        long links = 0;
        var linked = new HashSet<int>();
        using var insert = conn.CreateCommand();
        insert.CommandText = "INSERT OR REPLACE INTO doc_links (src, dst, kind, n) VALUES ($s, $d, $k, $n)";
        var ps = insert.CreateParameter(); ps.ParameterName = "$s"; insert.Parameters.Add(ps);
        var pd = insert.CreateParameter(); pd.ParameterName = "$d"; insert.Parameters.Add(pd);
        var pk = insert.CreateParameter(); pk.ParameterName = "$k"; insert.Parameters.Add(pk);
        var pn = insert.CreateParameter(); pn.ParameterName = "$n"; insert.Parameters.Add(pn);
        for (int src = 0; src < candidates.Count; src++)
        {
            var (dst, n, link) = candidates[src];
            var order = Enumerable.Range(0, dst.Length)
                .OrderByDescending(i => link[i]).ThenByDescending(i => n[i]).ThenBy(i => fanIn[dst[i]]).ThenBy(i => dst[i])
                .Take(MaxOutPerDoc);
            foreach (var i in order)
            {
                ps.Value = docIds[src]; pd.Value = docIds[dst[i]]; pk.Value = link[i] ? KindLink : KindRef; pn.Value = n[i];
                insert.ExecuteNonQuery();
                links++; linked.Add(src); linked.Add(dst[i]);
            }
        }
        foreach (var (k, v) in new[] { ("links_version", LinksVersion.ToString()), ("link_count", links.ToString()), ("linked_docs", linked.Count.ToString()) })
            Sql.Exec(conn, "INSERT INTO pack_meta (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value", k, v);
        return (links, linked.Count);
    }

    /// <summary>Add (or replace) the link table of a pack file in place, for a pack built before it had one.</summary>
    public static (long Links, long Linked) AddTo(string packPath)
    {
        using var conn = PackFormat.OpenPackWritable(packPath);
        using var tx = conn.BeginTransaction();
        var result = Rebuild(conn);
        tx.Commit();
        return result;
    }
}
