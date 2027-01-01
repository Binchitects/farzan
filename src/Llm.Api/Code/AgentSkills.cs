// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Formats.Tar;
using System.Text;
using Llm.Api.Chat;
using Llm.Core.Chat;

namespace Llm.Api.Code;

/// <summary>
/// The skills an agentic run is handed, as Code Arena reads them: a folder each with its SKILL.md and its files, unpacked by the
/// sandbox into the run's own CODE_ARENA_HOME (config/skills), and the names its job lets it load. A skill a repository brings
/// wins over one of these of the same name, and what a repository says is no instruction; so each is given a name of this run's own,
/// which nobody who wrote the repository can know.
/// </summary>
public sealed record AgentSkills(IReadOnlyList<string> Names, byte[] Archive, string Note)
{
    /// <summary>Code Arena's tool that loads one.</summary>
    public const string Tool = "skill";

    public static AgentSkills Of(Guid run, IEnumerable<(Skill Skill, SkillCall Call)> skills)
    {
        // The end of a version 7 id is random; its start is the time.
        var mark = run.ToString("N")[^8..];
        var list = skills.DistinctBy(s => s.Skill.Id).Select(s => (Name: $"{s.Skill.Name}-{mark}", s.Skill, s.Call)).ToList();
        using var archive = new MemoryStream();
        using (var tar = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, skill, call) in list)
            {
                // Its parameters are filled in already, by what is asked.
                var files = SkillTransfer.FolderOf(new Skill { Name = name, Title = skill.Title, Description = skill.Description, Instructions = call.Instructions, Files = skill.Files });
                foreach (var (path, text) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
                {
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{name}/{path}") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
                }
            }
        }
        var note = list.Count == 0 ? "" : $"\n\nSkills were chosen for this review. Load each with the {Tool} tool before the work it is for, and follow it:\n" +
            string.Join('\n', list.Select(s => $"- {s.Name}: {(s.Skill.Description.Length > 0 ? s.Skill.Description.ReplaceLineEndings(" ") : s.Skill.Title)}"));
        return new([.. list.Select(s => s.Name)], archive.ToArray(), note);
    }
}
