// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using LibGit2Sharp;

namespace Llm.Api.Knowledge;

/// <summary>Who wrote one wiki page and who last changed it, with when.</summary>
public sealed record PageAuthors(DocumentPerson Wrote, DocumentPerson? LastChanged);

/// <summary>Reads who wrote and changed each page of a GitLab wiki from its git history (GitLab's API does not say).</summary>
public interface IWikiHistory
{
    /// <summary>The pages by their file path in the wiki's repository ("dir/page.md"); null when the wiki could not be cloned (never throws for that).</summary>
    Task<IReadOnlyDictionary<string, PageAuthors>?> ReadAsync(string repositoryUrl, string? token, CancellationToken ct);
}

/// <summary>
/// The wiki's repository is cloned bare into a temporary folder (with the bot's token as a credential, never in the address or a
/// log), its commits are walked oldest first, and the folder is deleted. Only a clone that fails is reported, as null.
/// </summary>
public sealed partial class WikiHistory(ILogger<WikiHistory> log) : IWikiHistory
{
    public Task<IReadOnlyDictionary<string, PageAuthors>?> ReadAsync(string repositoryUrl, string? token, CancellationToken ct) =>
        Task.Run<IReadOnlyDictionary<string, PageAuthors>?>(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "wiki-" + Guid.NewGuid().ToString("N"));
            try
            {
                var options = new CloneOptions { IsBare = true };
                if (!string.IsNullOrEmpty(token))
                {
                    options.FetchOptions.CredentialsProvider = (_, _, _) => new UsernamePasswordCredentials { Username = "oauth2", Password = token };
                }
                Repository.Clone(repositoryUrl, folder, options);
                using var repo = new Repository(folder);
                return Authors(repo);
            }
            catch (Exception ex) when (ex is LibGit2SharpException or IOException or UnauthorizedAccessException)
            {
                // The message of a failed clone can carry the address, never the token (it is not in it).
                Failed(log, ex.GetType().Name);
                return null;
            }
            finally
            {
                Delete(folder);
            }
        }, ct);

    private static void Delete(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }
        // Git marks its objects read-only.
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(folder, recursive: true);
    }

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "A GitLab wiki could not be cloned to read who wrote its pages ({Error})")]
    private static partial void Failed(ILogger log, string error);

    /// <summary>Walks the history of the current branch from the oldest commit: a page's first commit is its author, its newest its last editor.</summary>
    public static Dictionary<string, PageAuthors> Authors(Repository repo)
    {
        var pages = new Dictionary<string, PageAuthors>(StringComparer.Ordinal);
        if (repo.Head.Tip is null)
        {
            return pages;
        }
        var commits = repo.Commits.QueryBy(new CommitFilter { SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Reverse, IncludeReachableFrom = repo.Head.Tip }).ToList();
        foreach (var commit in commits)
        {
            var parent = commit.Parents.FirstOrDefault();
            var changes = repo.Diff.Compare<TreeChanges>(parent?.Tree, commit.Tree);
            var who = new DocumentPerson(Name(commit.Author), Llm.Core.Experts.ExpertKinds.Author, commit.Author.When);
            foreach (var change in changes)
            {
                if (change.Status is ChangeKind.Deleted)
                {
                    pages.Remove(change.OldPath);
                    continue;
                }
                if (change.Status is ChangeKind.Renamed && pages.Remove(change.OldPath, out var moved))
                {
                    pages[change.Path] = moved;
                }
                var edit = who with { Kind = Llm.Core.Experts.ExpertKinds.Contributor };
                pages[change.Path] = pages.TryGetValue(change.Path, out var known)
                    ? known with { LastChanged = edit }
                    : new PageAuthors(who, null);
            }
        }
        return pages;
    }

    /// <summary>Their email when the commit gives a real one (the expert finder matches it to a person); else the name. GitLab's private "noreply" addresses name no one here.</summary>
    private static string Name(Signature s) =>
        s.Email.Length > 0 && !s.Email.Contains("noreply", StringComparison.OrdinalIgnoreCase) ? s.Email : s.Name;
}
