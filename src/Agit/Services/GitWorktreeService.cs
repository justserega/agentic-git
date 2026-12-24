using System.Globalization;
using System.Text;
using Agit.Models;

namespace Agit.Services;

public sealed class GitWorktreeService
{
    private readonly GitCliRunner _git;

    public GitWorktreeService(GitCliRunner? git = null)
    {
        _git = git ?? new GitCliRunner();
    }

    public async Task<(string? RootPath, string? Error)> ResolveRepositoryRootWithErrorAsync(
        string folderPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return (null, "Folder path is empty.");
        }

        if (!Directory.Exists(folderPath))
        {
            return (null, $"Directory does not exist or is not accessible: \"{folderPath}\".");
        }

        var topLevel = await _git.RunAsync(folderPath, ["rev-parse", "--show-toplevel"], cancellationToken);
        if (topLevel.IsSuccess && !string.IsNullOrWhiteSpace(topLevel.StandardOutput))
        {
            var resolved = topLevel.StandardOutput.Trim();
            // If user opened a linked worktree, resolve the primary worktree from worktree list.
            var listResult = await _git.RunAsync(resolved, ["worktree", "list", "--porcelain"], cancellationToken);
            if (listResult.IsSuccess)
            {
                var entries = GitWorktreeParser.ParseWorktreeListPorcelain(listResult.StandardOutput);
                if (entries.Count > 0)
                {
                    return (entries[0].Path, null);
                }
            }

            return (Path.GetFullPath(resolved), null);
        }

        // Support bare repositories as well.
        var bareCheck = await _git.RunAsync(folderPath, ["rev-parse", "--is-bare-repository"], cancellationToken);
        if (bareCheck.IsSuccess && bareCheck.StandardOutput.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return (Path.GetFullPath(folderPath), null);
        }

        var detail = string.IsNullOrWhiteSpace(topLevel.CombinedError)
            ? $"\"{folderPath}\" is not a Git repository (or Git worktree)."
            : $"{folderPath}: {topLevel.CombinedError}";
        return (null, detail);
    }

    public async Task<string?> ResolveRepositoryRootAsync(string folderPath, CancellationToken cancellationToken = default)
    {
        var (rootPath, _) = await ResolveRepositoryRootWithErrorAsync(folderPath, cancellationToken);
        return rootPath;
    }

    public async Task<IReadOnlyList<string>> ScanFolderForRepositoriesAsync(
        string workspaceFolder,
        CancellationToken cancellationToken = default)
    {
        var discovered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(workspaceFolder) || !Directory.Exists(workspaceFolder))
        {
            return [];
        }

        var ignoredNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", "node_modules", "bin", "obj", ".vs", ".idea", "packages", "dist", "build"
        };

        var candidates = new List<string> { workspaceFolder };
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(workspaceFolder))
            {
                var name = Path.GetFileName(dir);
                if (ignoredNames.Contains(name))
                {
                    continue;
                }

                candidates.Add(dir);
                try
                {
                    foreach (var subDir in Directory.EnumerateDirectories(dir))
                    {
                        var subName = Path.GetFileName(subDir);
                        if (!ignoredNames.Contains(subName) &&
                            (Directory.Exists(Path.Combine(subDir, ".git")) || File.Exists(Path.Combine(subDir, ".git"))))
                        {
                            candidates.Add(subDir);
                        }
                    }
                }
                catch
                {
                    // Skip unreadable nested folders.
                }
            }
        }
        catch
        {
            return [];
        }

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(Path.Combine(candidate, ".git")) &&
                !File.Exists(Path.Combine(candidate, ".git")) &&
                !File.Exists(Path.Combine(candidate, "HEAD")))
            {
                continue;
            }

            var root = await ResolveRepositoryRootAsync(candidate, cancellationToken);
            if (!string.IsNullOrWhiteSpace(root))
            {
                discovered.Add(root);
            }
        }

        return discovered.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<WorktreeInfo>> GetWorktreesAsync(
        string repoPath,
        CancellationToken cancellationToken = default)
    {
        var listResult = await _git.RunAsync(repoPath, ["worktree", "list", "--porcelain"], cancellationToken)
            .ConfigureAwait(false);
        if (!listResult.IsSuccess)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(listResult.CombinedError)
                    ? "Unable to list git worktrees."
                    : listResult.CombinedError);
        }

        var rawEntries = GitWorktreeParser.ParseWorktreeListPorcelain(listResult.StandardOutput);
        using var gate = new SemaphoreSlim(6);

        var tasks = rawEntries.Select(async entry =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await EnrichWorktreeAsync(entry, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        });

        var enriched = await Task.WhenAll(tasks).ConfigureAwait(false);
        return enriched;
    }

    public async Task<IReadOnlyList<string>> GetBranchesAsync(
        string repoPath,
        CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(
            repoPath,
            ["for-each-ref", "--sort=-committerdate", "--format=%(refname:short)", "refs/heads", "refs/remotes"],
            cancellationToken);

        if (!result.IsSuccess)
        {
            return [];
        }

        return result.StandardOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => !s.EndsWith("/HEAD", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<DiffLine>> GetFileDiffAsync(
        string worktreePath,
        ChangedFile file,
        CancellationToken cancellationToken = default,
        UncommittedDiffScope scope = UncommittedDiffScope.Combined)
    {
        var repoPath = file.IsInsideSubmodule
            ? Path.Combine(worktreePath, file.SubmodulePath!.Replace('/', Path.DirectorySeparatorChar))
            : worktreePath;
        var repoRelativePath = file.IsInsideSubmodule
            ? file.SubmoduleRelativePath
            : file.RelativePath;

        if (file.Kind == ChangedFileKind.Untracked)
        {
            return await Task.Run(
                () => ReadUntrackedPreviewAsync(repoPath, repoRelativePath, file.RelativePath, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        if (file.IsSubmoduleEntry)
        {
            return await GetSubmoduleEntryDiffAsync(repoPath, repoRelativePath, file, scope, cancellationToken)
                .ConfigureAwait(false);
        }

        var lines = new List<DiffLine>();

        var hasStaged = file.IndexStatus != '.' && file.IndexStatus != '?';
        var hasUnstaged = file.WorkTreeStatus != '.' && file.WorkTreeStatus != '?';

        var includeStaged = scope switch
        {
            UncommittedDiffScope.Staged => true,
            UncommittedDiffScope.Unstaged => false,
            _ => hasStaged
        };

        var includeUnstaged = scope switch
        {
            UncommittedDiffScope.Staged => false,
            UncommittedDiffScope.Unstaged => true,
            _ => hasUnstaged || !hasStaged
        };

        if (includeStaged)
        {
            var staged = await _git.RunAsync(
                repoPath,
                ["diff", "--cached", "--no-color", "--", repoRelativePath],
                cancellationToken).ConfigureAwait(false);

            if (staged.IsSuccess && !string.IsNullOrWhiteSpace(staged.StandardOutput))
            {
                if (scope == UncommittedDiffScope.Combined)
                {
                    lines.Add(new DiffLine(DiffLineKind.Info, "=== Staged changes (index) ==="));
                }

                lines.AddRange(GitWorktreeParser.ParseDiff(staged.StandardOutput));
            }
        }

        if (includeUnstaged)
        {
            var unstaged = await _git.RunAsync(
                repoPath,
                ["diff", "--no-color", "--", repoRelativePath],
                cancellationToken).ConfigureAwait(false);

            if (unstaged.IsSuccess && !string.IsNullOrWhiteSpace(unstaged.StandardOutput))
            {
                if (lines.Count > 0)
                {
                    lines.Add(new DiffLine(DiffLineKind.Info, string.Empty));
                    lines.Add(new DiffLine(DiffLineKind.Info, "=== Unstaged changes (working tree) ==="));
                }

                lines.AddRange(GitWorktreeParser.ParseDiff(unstaged.StandardOutput));
            }
        }

        if (lines.Count == 0)
        {
            lines.Add(new DiffLine(DiffLineKind.Info, "No textual diff available (binary file or mode-only change)."));
        }

        return lines;
    }

    private async Task<IReadOnlyList<DiffLine>> GetSubmoduleEntryDiffAsync(
        string repoPath,
        string repoRelativePath,
        ChangedFile file,
        UncommittedDiffScope scope,
        CancellationToken cancellationToken)
    {
        var lines = new List<DiffLine>();

        var hasStaged = file.IndexStatus != '.' && file.IndexStatus != '?';
        var hasUnstaged = file.WorkTreeStatus != '.' && file.WorkTreeStatus != '?';

        var includeStaged = scope switch
        {
            UncommittedDiffScope.Staged => true,
            UncommittedDiffScope.Unstaged => false,
            _ => hasStaged
        };

        var includeUnstaged = scope switch
        {
            UncommittedDiffScope.Staged => false,
            UncommittedDiffScope.Unstaged => true,
            _ => hasUnstaged || !hasStaged
        };

        if (includeStaged)
        {
            var stagedLines = await RunSubmoduleDiffSectionAsync(
                repoPath,
                repoRelativePath,
                cached: true,
                cancellationToken).ConfigureAwait(false);

            if (stagedLines.Count > 0)
            {
                if (scope == UncommittedDiffScope.Combined)
                {
                    lines.Add(new DiffLine(DiffLineKind.Info, "=== Staged submodule changes (index) ==="));
                }

                lines.AddRange(stagedLines);
            }
        }

        if (includeUnstaged)
        {
            var unstagedLines = await RunSubmoduleDiffSectionAsync(
                repoPath,
                repoRelativePath,
                cached: false,
                cancellationToken).ConfigureAwait(false);

            if (unstagedLines.Count > 0)
            {
                if (lines.Count > 0)
                {
                    lines.Add(new DiffLine(DiffLineKind.Info, string.Empty));
                    lines.Add(new DiffLine(DiffLineKind.Info, "=== Unstaged submodule changes (working tree) ==="));
                }

                lines.AddRange(unstagedLines);
            }
        }

        if (lines.Count == 0)
        {
            lines.Add(new DiffLine(DiffLineKind.Info, "No textual diff available for this submodule."));
        }

        return TruncateDiffLines(lines, maxDiffLines: 4000);
    }

    private async Task<IReadOnlyList<DiffLine>> RunSubmoduleDiffSectionAsync(
        string repoPath,
        string repoRelativePath,
        bool cached,
        CancellationToken cancellationToken)
    {
        List<string> BuildArgs(string? submoduleMode)
        {
            var args = new List<string> { "diff" };
            if (cached)
            {
                args.Add("--cached");
            }

            args.Add("--no-color");
            if (!string.IsNullOrEmpty(submoduleMode))
            {
                args.Add($"--submodule={submoduleMode}");
            }

            args.Add("--");
            args.Add(repoRelativePath);
            return args;
        }

        var logTask = _git.RunAsync(repoPath, BuildArgs("log"), cancellationToken);
        var diffTask = _git.RunAsync(repoPath, BuildArgs("diff"), cancellationToken);
        await Task.WhenAll(logTask, diffTask).ConfigureAwait(false);

        var combined = CombineSubmoduleLogAndDiff(
            logTask.Result.IsSuccess ? logTask.Result.StandardOutput : string.Empty,
            diffTask.Result.IsSuccess ? diffTask.Result.StandardOutput : string.Empty);

        if (combined.Count > 0)
        {
            return combined;
        }

        var fallback = await _git.RunAsync(repoPath, BuildArgs(null), cancellationToken).ConfigureAwait(false);
        return fallback.IsSuccess && !string.IsNullOrWhiteSpace(fallback.StandardOutput)
            ? GitWorktreeParser.ParseDiff(fallback.StandardOutput)
            : [];
    }

    private static List<DiffLine> CombineSubmoduleLogAndDiff(string logOutput, string diffOutput)
    {
        var result = new List<DiffLine>();
        var logLines = string.IsNullOrWhiteSpace(logOutput)
            ? []
            : logOutput.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var hasLogDetails = logLines.Length > 1
            || (logLines.Length == 1 && !string.IsNullOrWhiteSpace(logLines[0]));

        if (hasLogDetails)
        {
            foreach (var raw in logLines)
            {
                result.Add(new DiffLine(DiffLineKind.Info, raw));
            }
        }

        if (!string.IsNullOrWhiteSpace(diffOutput))
        {
            var parsedDiff = GitWorktreeParser.ParseDiff(diffOutput);
            if (parsedDiff.Count > 0)
            {
                // Avoid repeating the identical first "Submodule <path> ..." header line if log already displayed it.
                var startIndex = 0;
                if (result.Count > 0
                    && parsedDiff[0].Kind == DiffLineKind.Info
                    && string.Equals(parsedDiff[0].Text.Trim(), result[0].Text.Trim(), StringComparison.Ordinal))
                {
                    startIndex = 1;
                }

                if (startIndex < parsedDiff.Count)
                {
                    if (result.Count > 0)
                    {
                        result.Add(new DiffLine(DiffLineKind.Info, string.Empty));
                    }

                    for (var i = startIndex; i < parsedDiff.Count; i++)
                    {
                        result.Add(parsedDiff[i]);
                    }
                }
            }
        }

        return result;
    }

    private static IReadOnlyList<DiffLine> TruncateDiffLines(IReadOnlyList<DiffLine> lines, int maxDiffLines)
    {
        if (lines.Count <= maxDiffLines)
        {
            return lines;
        }

        var truncated = new List<DiffLine>(maxDiffLines + 1);
        for (var i = 0; i < maxDiffLines; i++)
        {
            truncated.Add(lines[i]);
        }

        truncated.Add(new DiffLine(DiffLineKind.Info, $"... diff truncated ({lines.Count - maxDiffLines} more lines)"));
        return truncated;
    }

    public async Task<IReadOnlyList<LocalBranchInfo>> GetLocalBranchesAsync(
        string repoPath,
        CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(
            repoPath,
            [
                "for-each-ref",
                "--sort=-committerdate",
                "--format=%(refname:short)%1f%(objectname:short)%1f%(contents:subject)%1f%(authorname)%1f%(committerdate:iso-strict)%1f%(upstream:short)%1f%(upstream:track)%1e",
                "refs/heads"
            ],
            cancellationToken).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return [];
        }

        return GitWorktreeParser.ParseLocalBranches(result.StandardOutput);
    }

    public async Task<IReadOnlyList<RemoteBranchInfo>> GetRemoteBranchesAsync(
        string repoPath,
        CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(
            repoPath,
            [
                "for-each-ref",
                "--sort=-committerdate",
                "--format=%(refname:short)%1f%(objectname:short)%1f%(contents:subject)%1f%(authorname)%1f%(committerdate:iso-strict)%1e",
                "refs/remotes"
            ],
            cancellationToken).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return [];
        }

        return GitWorktreeParser.ParseRemoteBranches(result.StandardOutput);
    }

    public async Task<IReadOnlyList<CommitEntry>> GetCommitsAsync(
        string worktreeOrRepoPath,
        int limit = 80,
        string? revision = null,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "log",
            "--topo-order",
            "--decorate=full",
            "-n",
            limit.ToString(CultureInfo.InvariantCulture),
            "--format=%H%x1f%h%x1f%s%x1f%an%x1f%cI%x1f%D%x1f%P%x1f%b%x1e"
        };

        if (!string.IsNullOrWhiteSpace(revision))
        {
            args.Add(revision);
        }

        var result = await _git.RunAsync(worktreeOrRepoPath, args, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return [];
        }

        return GitWorktreeParser.ParseCommitLog(result.StandardOutput);
    }

    public Task<IReadOnlyList<CommitEntry>> SearchCommitsAsync(
        string worktreeOrRepoPath,
        string query,
        int limit = 200,
        string? revision = null,
        CancellationToken cancellationToken = default)
    {
        var targetRef = string.IsNullOrWhiteSpace(revision) ? "HEAD" : revision;
        return SearchCommitsCoreAsync(
            worktreeOrRepoPath,
            query,
            limit,
            logRevisionArg: revision,
            includeAncestorRef: targetRef,
            excludeAncestorRef: null,
            markIncoming: false,
            cancellationToken);
    }

    public Task<IReadOnlyList<CommitEntry>> SearchIncomingCommitsAsync(
        string worktreeOrRepoPath,
        string localRef,
        string upstreamRef,
        string query,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(localRef) || string.IsNullOrWhiteSpace(upstreamRef))
        {
            return Task.FromResult<IReadOnlyList<CommitEntry>>([]);
        }

        return SearchCommitsCoreAsync(
            worktreeOrRepoPath,
            query,
            limit,
            logRevisionArg: $"{localRef}..{upstreamRef}",
            includeAncestorRef: upstreamRef,
            excludeAncestorRef: localRef,
            markIncoming: true,
            cancellationToken);
    }

    private async Task<IReadOnlyList<CommitEntry>> SearchCommitsCoreAsync(
        string worktreeOrRepoPath,
        string query,
        int limit,
        string? logRevisionArg,
        string includeAncestorRef,
        string? excludeAncestorRef,
        bool markIncoming,
        CancellationToken cancellationToken)
    {
        var parsed = CommitSearchHelper.Parse(query);
        if (parsed.IsEmpty)
        {
            return [];
        }

        const string commitFormat = "--format=%H%x1f%h%x1f%s%x1f%an%x1f%cI%x1f%D%x1f%P%x1f%b%x1e";
        var pathspecs = parsed.FileTerms
            .Select(CommitSearchHelper.BuildGitPathspec)
            .Where(p => p.Length > 0)
            .ToList();

        Task<IReadOnlyList<CommitEntry>> RunLogQueryAsync(
            IReadOnlyList<string> grepTerms,
            IReadOnlyList<string> authorTerms)
        {
            var args = new List<string>
            {
                "log",
                "--topo-order",
                "--decorate=full",
                "--fixed-strings",
                "-i",
                "-n",
                limit.ToString(CultureInfo.InvariantCulture),
                commitFormat
            };

            if (grepTerms.Count > 1)
            {
                args.Add("--all-match");
            }

            foreach (var grep in grepTerms)
            {
                args.Add($"--grep={grep}");
            }

            foreach (var author in authorTerms)
            {
                args.Add($"--author={author}");
            }

            if (!string.IsNullOrWhiteSpace(logRevisionArg))
            {
                args.Add(logRevisionArg);
            }

            if (pathspecs.Count > 0)
            {
                args.Add("--");
                args.AddRange(pathspecs);
            }

            return RunCommitLogAsync(worktreeOrRepoPath, args, cancellationToken);
        }

        var tasks = new List<Task<IReadOnlyList<CommitEntry>>>();

        if (parsed.HasShaFilters)
        {
            tasks.Add(ResolveShaCommitsInRangeAsync(
                worktreeOrRepoPath,
                parsed.ShaTerms[0],
                includeAncestorRef,
                excludeAncestorRef,
                pathspecs,
                commitFormat,
                cancellationToken));
        }
        else if (parsed.FreeTerms.Count == 0)
        {
            // Only author: and/or file: filters specified.
            var firstAuthor = parsed.AuthorTerms.Count > 0 ? new[] { parsed.AuthorTerms[0] } : Array.Empty<string>();
            tasks.Add(RunLogQueryAsync([], firstAuthor));
        }
        else
        {
            var explicitAuthor = parsed.AuthorTerms.Count > 0 ? new[] { parsed.AuthorTerms[0] } : Array.Empty<string>();

            // 1. Match all free terms against commit messages (subject + body).
            tasks.Add(RunLogQueryAsync(parsed.FreeTerms, explicitAuthor));

            // 2. Match free terms against author (when no explicit author: filter was given).
            if (!parsed.HasAuthorFilters)
            {
                if (parsed.FreeTerms.Count == 1)
                {
                    tasks.Add(RunLogQueryAsync([], parsed.FreeTerms));
                }
                else
                {
                    // Support combinations like "alice modal" or "modal alice" or multi-word author "john doe".
                    var authorCandidateCount = Math.Min(parsed.FreeTerms.Count, 3);
                    for (var i = 0; i < authorCandidateCount; i++)
                    {
                        var candidateAuthor = parsed.FreeTerms[i];
                        var otherTerms = parsed.FreeTerms.Where((_, idx) => idx != i).ToArray();
                        tasks.Add(RunLogQueryAsync(otherTerms, [candidateAuthor]));
                    }

                    tasks.Add(RunLogQueryAsync([], [parsed.FreeTerms[0]]));
                }
            }

            // 3. Match potential SHA prefixes against commits reachable in the target range.
            foreach (var term in parsed.FreeTerms)
            {
                if (CommitSearchHelper.IsPotentialSha(term))
                {
                    tasks.Add(ResolveShaCommitsInRangeAsync(
                        worktreeOrRepoPath,
                        term,
                        includeAncestorRef,
                        excludeAncestorRef,
                        pathspecs,
                        commitFormat,
                        cancellationToken));
                }
            }
        }

        var batches = await Task.WhenAll(tasks).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<(CommitEntry Entry, int Order)>();
        var order = 0;

        foreach (var batch in batches)
        {
            foreach (var entry in batch)
            {
                if (!seen.Add(entry.FullSha))
                {
                    continue;
                }

                if (!CommitSearchHelper.MatchesEntry(entry, parsed))
                {
                    continue;
                }

                var finalEntry = markIncoming ? entry with { IsIncoming = true } : entry;
                merged.Add((finalEntry, order++));
            }
        }

        return merged
            .OrderByDescending(x => x.Entry.Date ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.Order)
            .Take(limit)
            .Select(x => x.Entry)
            .ToList();
    }

    private async Task<IReadOnlyList<CommitEntry>> RunCommitLogAsync(
        string worktreeOrRepoPath,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        var result = await _git.RunAsync(worktreeOrRepoPath, args, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess || string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return [];
        }

        return GitWorktreeParser.ParseCommitLog(result.StandardOutput);
    }

    private async Task<IReadOnlyList<CommitEntry>> ResolveShaCommitsInRangeAsync(
        string worktreeOrRepoPath,
        string shaPrefix,
        string includeAncestorRef,
        string? excludeAncestorRef,
        IReadOnlyList<string> pathspecs,
        string commitFormat,
        CancellationToken cancellationToken)
    {
        if (!CommitSearchHelper.IsPotentialSha(shaPrefix))
        {
            return [];
        }

        var disambiguate = await _git.RunAsync(
            worktreeOrRepoPath,
            ["rev-parse", $"--disambiguate={shaPrefix}"],
            cancellationToken).ConfigureAwait(false);

        if (!disambiguate.IsSuccess || string.IsNullOrWhiteSpace(disambiguate.StandardOutput))
        {
            return [];
        }

        var candidates = disambiguate.StandardOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length >= 7)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();

        if (candidates.Count == 0)
        {
            return [];
        }

        var matchingShas = new List<string>();
        foreach (var sha in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Verify this object is a commit reachable from includeAncestorRef.
            var includeRes = await _git.RunAsync(
                worktreeOrRepoPath,
                ["merge-base", "--is-ancestor", $"{sha}^{{commit}}", includeAncestorRef],
                cancellationToken).ConfigureAwait(false);

            if (!includeRes.IsSuccess)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(excludeAncestorRef))
            {
                var excludeRes = await _git.RunAsync(
                    worktreeOrRepoPath,
                    ["merge-base", "--is-ancestor", $"{sha}^{{commit}}", excludeAncestorRef],
                    cancellationToken).ConfigureAwait(false);

                if (excludeRes.IsSuccess)
                {
                    continue;
                }
            }

            matchingShas.Add(sha);
        }

        if (matchingShas.Count == 0)
        {
            return [];
        }

        var args = new List<string>
        {
            "log",
            "--no-walk=sorted",
            "--decorate=full",
            commitFormat
        };
        args.AddRange(matchingShas);

        if (pathspecs.Count > 0)
        {
            args.Add("--");
            args.AddRange(pathspecs);
        }

        return await RunCommitLogAsync(worktreeOrRepoPath, args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CommitEntry>> GetIncomingCommitsAsync(
        string worktreeOrRepoPath,
        string localRef,
        string upstreamRef,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(localRef) || string.IsNullOrWhiteSpace(upstreamRef))
        {
            return [];
        }

        var result = await _git.RunAsync(
            worktreeOrRepoPath,
            [
                "log",
                "--topo-order",
                "--decorate=full",
                "-n",
                limit.ToString(CultureInfo.InvariantCulture),
                "--format=%H%x1f%h%x1f%s%x1f%an%x1f%cI%x1f%D%x1f%P%x1f%b%x1e",
                $"{localRef}..{upstreamRef}"
            ],
            cancellationToken).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return [];
        }

        return GitWorktreeParser.ParseCommitLog(result.StandardOutput)
            .Select(c => c with { IsIncoming = true })
            .ToList();
    }

    public async Task<HashSet<string>> GetOutgoingCommitShasAsync(
        string worktreeOrRepoPath,
        string localRef,
        string? upstreamRef,
        int aheadCount,
        int limit = 80,
        CancellationToken cancellationToken = default)
    {
        var resultSet = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(localRef))
        {
            return resultSet;
        }

        IReadOnlyList<string> args;
        if (!string.IsNullOrWhiteSpace(upstreamRef))
        {
            if (aheadCount <= 0)
            {
                return resultSet;
            }

            args = ["rev-list", "-n", limit.ToString(CultureInfo.InvariantCulture), $"{upstreamRef}..{localRef}"];
        }
        else
        {
            // No upstream yet: highlight local commits not present on any remote, only if at least one remote ref exists.
            var hasRemotes = await _git.RunAsync(
                worktreeOrRepoPath,
                ["for-each-ref", "--count=1", "--format=%(refname)", "refs/remotes"],
                cancellationToken).ConfigureAwait(false);

            if (!hasRemotes.IsSuccess || string.IsNullOrWhiteSpace(hasRemotes.StandardOutput))
            {
                return resultSet;
            }

            args = ["rev-list", "-n", limit.ToString(CultureInfo.InvariantCulture), localRef, "--not", "--remotes"];
        }

        var revRes = await _git.RunAsync(worktreeOrRepoPath, args, cancellationToken).ConfigureAwait(false);
        if (!revRes.IsSuccess || string.IsNullOrWhiteSpace(revRes.StandardOutput))
        {
            return resultSet;
        }

        foreach (var line in revRes.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var sha = line.Trim();
            if (sha.Length > 0)
            {
                resultSet.Add(sha);
            }
        }

        return resultSet;
    }

    public async Task<GitCommandResult> FetchAsync(
        string repoPath,
        CancellationToken cancellationToken = default)
    {
        return await _git.RunAsync(
            repoPath,
            ["fetch", "--all", "--prune", "--quiet"],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);
    }

    public async Task<GitCommandResult> PullWorktreeAsync(
        string worktreePath,
        bool rebase = false,
        CancellationToken cancellationToken = default)
    {
        return await _git.RunAsync(
            worktreePath,
            ["pull", rebase ? "--rebase" : "--no-rebase"],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);
    }

    public static bool HasSubmodules(string? worktreePath)
    {
        return !string.IsNullOrWhiteSpace(worktreePath)
            && File.Exists(Path.Combine(worktreePath, ".gitmodules"));
    }

    public async Task<IReadOnlyList<SubmoduleStatusEntry>> GetSubmoduleStatusAsync(
        string worktreePath,
        CancellationToken cancellationToken = default)
    {
        if (!HasSubmodules(worktreePath))
        {
            return [];
        }

        var res = await _git.RunAsync(
            worktreePath,
            ["submodule", "status", "--recursive"],
            cancellationToken,
            timeoutMs: 15000,
            isReadOnly: true);

        if (!res.IsSuccess || string.IsNullOrWhiteSpace(res.StandardOutput))
        {
            return [];
        }

        return ParseSubmoduleStatus(res.StandardOutput);
    }

    public static IReadOnlyList<SubmoduleStatusEntry> ParseSubmoduleStatus(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return [];
        }

        var result = new List<SubmoduleStatusEntry>();
        var lines = stdout.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            if (rawLine.Length < 43)
            {
                continue;
            }

            var statusChar = rawLine[0];
            if (statusChar is not (' ' or '-' or '+' or 'U'))
            {
                continue;
            }

            var rest = rawLine[1..];
            var firstSpace = rest.IndexOf(' ');
            if (firstSpace < 7)
            {
                continue;
            }

            var sha = rest[..firstSpace];
            var remainder = rest[(firstSpace + 1)..].TrimEnd();
            if (string.IsNullOrWhiteSpace(remainder))
            {
                continue;
            }

            string path = remainder;
            string? describe = null;
            if (remainder.EndsWith(')'))
            {
                var openParen = remainder.LastIndexOf(" (", StringComparison.Ordinal);
                if (openParen > 0)
                {
                    path = remainder[..openParen];
                    describe = remainder[(openParen + 2)..^1];
                }
            }

            result.Add(new SubmoduleStatusEntry(path, sha, statusChar, describe));
        }

        return result;
    }

    public async Task<GitCommandResult> UpdateSubmodulesAsync(
        string worktreePath,
        bool init = false,
        bool recursive = true,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "submodule", "update" };
        if (init)
        {
            args.Add("--init");
        }

        if (recursive)
        {
            args.Add("--recursive");
        }

        return await _git.RunAsync(
            worktreePath,
            args,
            cancellationToken,
            timeoutMs: 180000,
            isReadOnly: false);
    }

    public async Task<GitCommandResult> PullLocalBranchAsync(
        string repoPath,
        string branchName,
        string? checkedOutWorktreePath = null,
        bool rebase = false,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(checkedOutWorktreePath) && Directory.Exists(checkedOutWorktreePath))
        {
            return await PullWorktreeAsync(checkedOutWorktreePath, rebase, cancellationToken);
        }

        var remoteRes = await _git.RunAsync(repoPath, ["config", "--get", $"branch.{branchName}.remote"], cancellationToken);
        var mergeRes = await _git.RunAsync(repoPath, ["config", "--get", $"branch.{branchName}.merge"], cancellationToken);

        var remote = remoteRes.IsSuccess ? remoteRes.StandardOutput.Trim() : string.Empty;
        var mergeRef = mergeRes.IsSuccess ? mergeRes.StandardOutput.Trim() : string.Empty;

        if (string.IsNullOrWhiteSpace(remote) || string.IsNullOrWhiteSpace(mergeRef))
        {
            return new GitCommandResult(
                -1,
                string.Empty,
                $"Branch \"{branchName}\" has no upstream tracking branch configured.");
        }

        const string headsPrefix = "refs/heads/";
        var remoteBranch = mergeRef.StartsWith(headsPrefix, StringComparison.Ordinal)
            ? mergeRef[headsPrefix.Length..]
            : mergeRef;

        var remoteTrackingRef = $"refs/remotes/{remote}/{remoteBranch}";

        // 1. Update the remote-tracking ref first (never fails on diverged local branch).
        var fetchRes = await _git.RunAsync(
            repoPath,
            [
                "fetch",
                remote,
                $"+refs/heads/{remoteBranch}:{remoteTrackingRef}"
            ],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);

        if (!fetchRes.IsSuccess)
        {
            return fetchRes;
        }

        // 2. Integrate remote-tracking ref into local branch in memory (fast-forward, merge-tree, or replay).
        return await IntegrateLocalBranchInMemoryAsync(
            repoPath,
            branchName,
            remoteTrackingRef,
            $"{remote}/{remoteBranch}",
            rebase,
            cancellationToken);
    }

    public async Task<GitCommandResult> IntegrateLocalBranchInMemoryAsync(
        string repoPath,
        string branchName,
        string upstreamRef,
        string upstreamDisplayName,
        bool rebase,
        CancellationToken cancellationToken = default)
    {
        var localRef = $"refs/heads/{branchName}";

        var localShaRes = await _git.RunAsync(repoPath, ["rev-parse", "--verify", $"{localRef}^{{commit}}"], cancellationToken);
        if (!localShaRes.IsSuccess || string.IsNullOrWhiteSpace(localShaRes.StandardOutput))
        {
            return new GitCommandResult(-1, string.Empty, $"Local branch \"{branchName}\" could not be resolved.");
        }

        var upstreamShaRes = await _git.RunAsync(repoPath, ["rev-parse", "--verify", $"{upstreamRef}^{{commit}}"], cancellationToken);
        if (!upstreamShaRes.IsSuccess || string.IsNullOrWhiteSpace(upstreamShaRes.StandardOutput))
        {
            return new GitCommandResult(-1, string.Empty, $"Upstream ref \"{upstreamDisplayName}\" could not be resolved.");
        }

        var localSha = localShaRes.StandardOutput.Trim();
        var upstreamSha = upstreamShaRes.StandardOutput.Trim();

        if (string.Equals(localSha, upstreamSha, StringComparison.OrdinalIgnoreCase))
        {
            return new GitCommandResult(0, "Already up to date.", string.Empty);
        }

        // Check if upstream is already contained in local (strictly ahead).
        var upstreamIsAncestor = await _git.RunAsync(
            repoPath,
            ["merge-base", "--is-ancestor", upstreamSha, localSha],
            cancellationToken);
        if (upstreamIsAncestor.IsSuccess)
        {
            return new GitCommandResult(0, "Already up to date.", string.Empty);
        }

        // Fast-forward if local is a direct ancestor of upstream.
        var localIsAncestor = await _git.RunAsync(
            repoPath,
            ["merge-base", "--is-ancestor", localSha, upstreamSha],
            cancellationToken);
        if (localIsAncestor.IsSuccess)
        {
            var ffRes = await _git.RunAsync(
                repoPath,
                ["update-ref", "-m", $"pull: Fast-forward to {upstreamDisplayName}", localRef, upstreamSha, localSha],
                cancellationToken,
                isReadOnly: false);

            return ffRes.IsSuccess
                ? new GitCommandResult(0, $"Fast-forwarded {branchName} to {upstreamSha[..Math.Min(7, upstreamSha.Length)]}.", string.Empty)
                : ffRes;
        }

        // Diverged branch: perform conflict-free in-memory rebase or merge without touching any worktree.
        return rebase
            ? await RebaseLocalBranchInMemoryAsync(repoPath, branchName, localRef, localSha, upstreamSha, upstreamDisplayName, cancellationToken)
            : await MergeLocalBranchInMemoryAsync(repoPath, branchName, localRef, localSha, upstreamSha, upstreamDisplayName, cancellationToken);
    }

    private async Task<GitCommandResult> MergeLocalBranchInMemoryAsync(
        string repoPath,
        string branchName,
        string localRef,
        string localSha,
        string upstreamSha,
        string upstreamDisplayName,
        CancellationToken cancellationToken)
    {
        var mergeTreeRes = await _git.RunAsync(
            repoPath,
            ["merge-tree", "--write-tree", "--name-only", localSha, upstreamSha],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);

        if (mergeTreeRes.ExitCode == 1)
        {
            var conflictFiles = ParseMergeTreeConflictFiles(mergeTreeRes.StandardOutput);
            var conflictDetail = FormatInMemoryConflictError("merge", branchName, conflictFiles);
            return new GitCommandResult(1, string.Empty, conflictDetail);
        }

        if (!mergeTreeRes.IsSuccess)
        {
            return new GitCommandResult(
                mergeTreeRes.ExitCode,
                string.Empty,
                string.IsNullOrWhiteSpace(mergeTreeRes.CombinedError)
                    ? "In-memory merge failed (requires Git 2.38+)."
                    : mergeTreeRes.CombinedError);
        }

        var treeSha = mergeTreeRes.StandardOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim();

        if (string.IsNullOrWhiteSpace(treeSha))
        {
            return new GitCommandResult(-1, string.Empty, "git merge-tree did not return a tree hash.");
        }

        var commitMsg = $"Merge remote-tracking branch '{upstreamDisplayName}' into {branchName}";
        var commitTreeRes = await _git.RunAsync(
            repoPath,
            ["commit-tree", treeSha, "-p", localSha, "-p", upstreamSha, "-m", commitMsg],
            cancellationToken,
            isReadOnly: false);

        if (!commitTreeRes.IsSuccess || string.IsNullOrWhiteSpace(commitTreeRes.StandardOutput))
        {
            return new GitCommandResult(
                commitTreeRes.ExitCode,
                string.Empty,
                string.IsNullOrWhiteSpace(commitTreeRes.CombinedError)
                    ? "Failed to create merge commit."
                    : commitTreeRes.CombinedError);
        }

        var newCommitSha = commitTreeRes.StandardOutput.Trim();
        var updateRes = await _git.RunAsync(
            repoPath,
            ["update-ref", "-m", $"pull: Merge {upstreamDisplayName} (in-memory)", localRef, newCommitSha, localSha],
            cancellationToken,
            isReadOnly: false);

        return updateRes.IsSuccess
            ? new GitCommandResult(0, $"Merged {upstreamDisplayName} into {branchName} (in-memory).", string.Empty)
            : updateRes;
    }

    private async Task<GitCommandResult> RebaseLocalBranchInMemoryAsync(
        string repoPath,
        string branchName,
        string localRef,
        string localSha,
        string upstreamSha,
        string upstreamDisplayName,
        CancellationToken cancellationToken)
    {
        var replayRes = await _git.RunAsync(
            repoPath,
            ["replay", "--onto", upstreamSha, $"{upstreamSha}..{localRef}"],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);

        if (replayRes.ExitCode == 1 && string.IsNullOrWhiteSpace(replayRes.StandardError))
        {
            // git replay exits with code 1 and empty stderr on merge conflicts.
            // Probe merge-tree to list conflicting files if possible.
            IReadOnlyList<string> conflictFiles = [];
            var probeRes = await _git.RunAsync(
                repoPath,
                ["merge-tree", "--write-tree", "--name-only", localSha, upstreamSha],
                cancellationToken);
            if (probeRes.ExitCode == 1)
            {
                conflictFiles = ParseMergeTreeConflictFiles(probeRes.StandardOutput);
            }

            return new GitCommandResult(1, string.Empty, FormatInMemoryConflictError("rebase", branchName, conflictFiles));
        }

        if (!replayRes.IsSuccess)
        {
            var err = replayRes.CombinedError;
            if (err.Contains("is not a git command", StringComparison.OrdinalIgnoreCase))
            {
                err = "In-memory rebase requires Git 2.44+ (git replay). Uncheck Rebase to use in-memory merge, or open this branch in a worktree.";
            }

            return new GitCommandResult(
                replayRes.ExitCode,
                string.Empty,
                string.IsNullOrWhiteSpace(err) ? "In-memory rebase failed." : err);
        }

        var expectedPrefix = $"update {localRef} ";
        string? newCommitSha = null;
        foreach (var rawLine in replayRes.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith(expectedPrefix, StringComparison.Ordinal))
            {
                var rest = line[expectedPrefix.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (rest.Length >= 1)
                {
                    newCommitSha = rest[0].Trim();
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(newCommitSha))
        {
            return new GitCommandResult(
                -1,
                string.Empty,
                $"git replay did not produce an update for \"{branchName}\".");
        }

        var updateRes = await _git.RunAsync(
            repoPath,
            ["update-ref", "-m", $"pull: Rebase onto {upstreamDisplayName} (in-memory)", localRef, newCommitSha, localSha],
            cancellationToken,
            isReadOnly: false);

        return updateRes.IsSuccess
            ? new GitCommandResult(0, $"Rebased {branchName} onto {upstreamDisplayName} (in-memory).", string.Empty)
            : updateRes;
    }

    private static IReadOnlyList<string> ParseMergeTreeConflictFiles(string mergeTreeStdout)
    {
        if (string.IsNullOrWhiteSpace(mergeTreeStdout))
        {
            return [];
        }

        var lines = mergeTreeStdout.Replace("\r\n", "\n").Split('\n');
        var files = new List<string>();
        // Line 0 is the written tree SHA; lines 1..first-empty-line are conflicting file paths (--name-only).
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                break;
            }

            files.Add(line);
        }

        return files;
    }

    private static string FormatInMemoryConflictError(
        string operation,
        string branchName,
        IReadOnlyList<string> conflictFiles)
    {
        var sb = new StringBuilder();
        sb.Append($"Cannot {operation} \"{branchName}\" in memory due to merge conflicts");

        if (conflictFiles.Count > 0)
        {
            sb.AppendLine(" in:");
            foreach (var file in conflictFiles.Take(12))
            {
                sb.AppendLine($"  • {file}");
            }

            if (conflictFiles.Count > 12)
            {
                sb.AppendLine($"  … and {conflictFiles.Count - 12} more file(s)");
            }
        }
        else
        {
            sb.AppendLine(".");
        }

        sb.AppendLine();
        sb.Append("No changes were applied. Use Checkout → + New Worktree... to open this branch and resolve conflicts.");
        return sb.ToString();
    }

    public async Task<GitCommandResult> PushWorktreeAsync(
        string worktreePath,
        bool hasUpstream,
        CancellationToken cancellationToken = default)
    {
        if (hasUpstream)
        {
            return await _git.RunAsync(
                worktreePath,
                ["push"],
                cancellationToken,
                timeoutMs: 60000,
                isReadOnly: false);
        }

        var defaultRemote = await GetDefaultRemoteAsync(worktreePath, cancellationToken);
        if (string.IsNullOrWhiteSpace(defaultRemote))
        {
            return new GitCommandResult(
                -1,
                string.Empty,
                "No Git remote is configured for this repository.");
        }

        return await _git.RunAsync(
            worktreePath,
            ["push", "-u", defaultRemote, "HEAD"],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);
    }

    public async Task<GitCommandResult> PushLocalBranchAsync(
        string repoPath,
        string branchName,
        bool hasUpstream,
        string? checkedOutWorktreePath = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(checkedOutWorktreePath) && Directory.Exists(checkedOutWorktreePath))
        {
            return await PushWorktreeAsync(checkedOutWorktreePath, hasUpstream, cancellationToken);
        }

        if (hasUpstream)
        {
            var remoteRes = await _git.RunAsync(repoPath, ["config", "--get", $"branch.{branchName}.remote"], cancellationToken);
            var mergeRes = await _git.RunAsync(repoPath, ["config", "--get", $"branch.{branchName}.merge"], cancellationToken);

            var remote = remoteRes.IsSuccess ? remoteRes.StandardOutput.Trim() : string.Empty;
            var mergeRef = mergeRes.IsSuccess ? mergeRes.StandardOutput.Trim() : string.Empty;

            if (!string.IsNullOrWhiteSpace(remote) && !string.IsNullOrWhiteSpace(mergeRef))
            {
                const string headsPrefix = "refs/heads/";
                var remoteBranch = mergeRef.StartsWith(headsPrefix, StringComparison.Ordinal)
                    ? mergeRef[headsPrefix.Length..]
                    : mergeRef;

                return await _git.RunAsync(
                    repoPath,
                    ["push", remote, $"refs/heads/{branchName}:refs/heads/{remoteBranch}"],
                    cancellationToken,
                    timeoutMs: 60000,
                    isReadOnly: false);
            }
        }

        var defaultRemote = await GetDefaultRemoteAsync(repoPath, cancellationToken);
        if (string.IsNullOrWhiteSpace(defaultRemote))
        {
            return new GitCommandResult(
                -1,
                string.Empty,
                "No Git remote is configured for this repository.");
        }

        return await _git.RunAsync(
            repoPath,
            ["push", "-u", defaultRemote, $"refs/heads/{branchName}:refs/heads/{branchName}"],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);
    }

    public async Task<string?> GetDefaultRemoteAsync(
        string worktreeOrRepoPath,
        CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(worktreeOrRepoPath, ["remote"], cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess || string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return null;
        }

        var remotes = result.StandardOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Trim())
            .Where(r => r.Length > 0)
            .ToList();

        if (remotes.Count == 0)
        {
            return null;
        }

        return remotes.FirstOrDefault(r => r.Equals("origin", StringComparison.OrdinalIgnoreCase))
            ?? remotes[0];
    }

    public async Task<CommitDetails?> GetCommitDetailsAsync(
        string worktreeOrRepoPath,
        string commitSha,
        CancellationToken cancellationToken = default)
    {
        var showTask = _git.RunAsync(
            worktreeOrRepoPath,
            [
                "show",
                "-s",
                "--decorate=full",
                "--format=%H%x1f%h%x1f%T%x1f%P%x1f%an%x1f%ae%x1f%aI%x1f%cn%x1f%ce%x1f%cI%x1f%G?%x1f%GS%x1f%GK%x1f%D%x1f%s%x1f%b",
                commitSha
            ],
            cancellationToken);

        var statTask = _git.RunAsync(
            worktreeOrRepoPath,
            ["show", "--shortstat", "--format=", "-m", "--first-parent", commitSha],
            cancellationToken);

        var branchesTask = _git.RunAsync(
            worktreeOrRepoPath,
            ["branch", "-a", "--contains", commitSha],
            cancellationToken);

        await Task.WhenAll(showTask, statTask, branchesTask).ConfigureAwait(false);

        if (!showTask.Result.IsSuccess)
        {
            return null;
        }

        return GitWorktreeParser.ParseCommitDetails(
            showTask.Result.StandardOutput,
            statTask.Result.IsSuccess ? statTask.Result.StandardOutput : null,
            branchesTask.Result.IsSuccess ? branchesTask.Result.StandardOutput : null);
    }

    public async Task<IReadOnlyList<ChangedFile>> GetCommitFilesAsync(
        string worktreePath,
        string commitSha,
        CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(
            worktreePath,
            ["diff-tree", "--no-commit-id", "--raw", "-r", "-m", "--first-parent", "--root", "-M", commitSha],
            cancellationToken).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return [];
        }

        return GitWorktreeParser.ParseCommitRawStatus(result.StandardOutput);
    }

    public async Task<IReadOnlyList<DiffLine>> GetCommitFileDiffAsync(
        string worktreePath,
        string commitSha,
        ChangedFile file,
        CancellationToken cancellationToken = default)
    {
        List<string> BuildShowArgs(string? submoduleMode)
        {
            var args = new List<string>
            {
                "show",
                "--no-color",
                "--format=",
                "-m",
                "--first-parent",
                "-M"
            };

            if (!string.IsNullOrEmpty(submoduleMode))
            {
                args.Add($"--submodule={submoduleMode}");
            }

            args.Add(commitSha);
            args.Add("--");

            if (!string.IsNullOrEmpty(file.OriginalPath))
            {
                args.Add(file.OriginalPath);
            }

            args.Add(file.RelativePath);
            return args;
        }

        IReadOnlyList<DiffLine> lines;
        if (file.IsSubmoduleEntry)
        {
            var logTask = _git.RunAsync(worktreePath, BuildShowArgs("log"), cancellationToken);
            var diffTask = _git.RunAsync(worktreePath, BuildShowArgs("diff"), cancellationToken);
            await Task.WhenAll(logTask, diffTask).ConfigureAwait(false);

            var combined = CombineSubmoduleLogAndDiff(
                logTask.Result.IsSuccess ? logTask.Result.StandardOutput : string.Empty,
                diffTask.Result.IsSuccess ? diffTask.Result.StandardOutput : string.Empty);

            if (combined.Count > 0)
            {
                lines = combined;
            }
            else
            {
                var fallback = await _git.RunAsync(worktreePath, BuildShowArgs(null), cancellationToken)
                    .ConfigureAwait(false);
                if (!fallback.IsSuccess)
                {
                    return [new DiffLine(DiffLineKind.Info, $"Error loading commit diff: {fallback.CombinedError}")];
                }

                lines = GitWorktreeParser.ParseDiff(fallback.StandardOutput);
            }
        }
        else
        {
            var result = await _git.RunAsync(worktreePath, BuildShowArgs(null), cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return [new DiffLine(DiffLineKind.Info, $"Error loading commit diff: {result.CombinedError}")];
            }

            lines = GitWorktreeParser.ParseDiff(result.StandardOutput);
        }

        if (lines.Count == 0)
        {
            return [new DiffLine(DiffLineKind.Info, "No textual diff available (binary file or mode-only change).")];
        }

        return TruncateDiffLines(lines, maxDiffLines: 4000);
    }

    public async Task<GitCommandResult> AddWorktreeAsync(
        string repoPath,
        string targetPath,
        string branchName,
        bool createNewBranch,
        string? baseRef,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "worktree", "add" };

        if (createNewBranch)
        {
            args.Add("-b");
            args.Add(branchName);
            args.Add(targetPath);
            if (!string.IsNullOrWhiteSpace(baseRef))
            {
                args.Add(baseRef);
            }
        }
        else
        {
            args.Add(targetPath);
            args.Add(branchName);
        }

        return await _git.RunAsync(repoPath, args, cancellationToken, timeoutMs: 30000);
    }

    public async Task<GitCommandResult> RemoveWorktreeAsync(
        string repoPath,
        string worktreePath,
        bool force,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "worktree", "remove" };
        if (force)
        {
            args.Add("--force");
        }

        args.Add(worktreePath);
        return await _git.RunAsync(repoPath, args, cancellationToken, timeoutMs: 30000);
    }

    public async Task<GitCommandResult> SetWorktreeLockAsync(
        string repoPath,
        string worktreePath,
        bool locked,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "worktree", locked ? "lock" : "unlock" };
        if (locked && !string.IsNullOrWhiteSpace(reason))
        {
            args.Add("--reason");
            args.Add(reason);
        }

        args.Add(worktreePath);
        return await _git.RunAsync(repoPath, args, cancellationToken);
    }

    public async Task<GitCommandResult> PruneWorktreesAsync(
        string repoPath,
        CancellationToken cancellationToken = default)
    {
        return await _git.RunAsync(repoPath, ["worktree", "prune"], cancellationToken, isReadOnly: false);
    }

    public async Task<GitCommandResult> CheckoutBranchInWorktreeAsync(
        string worktreePath,
        string branchName,
        CancellationToken cancellationToken = default)
    {
        return await _git.RunAsync(
            worktreePath,
            ["switch", branchName],
            cancellationToken,
            timeoutMs: 30000,
            isReadOnly: false);
    }

    public async Task<GitCommandResult> CheckoutRemoteBranchInWorktreeAsync(
        string worktreePath,
        string localBranchName,
        string remoteBranchFullName,
        bool localBranchExists,
        CancellationToken cancellationToken = default)
    {
        string[] args = localBranchExists
            ? ["switch", localBranchName]
            : ["switch", "-c", localBranchName, "--track", remoteBranchFullName];

        return await _git.RunAsync(
            worktreePath,
            args,
            cancellationToken,
            timeoutMs: 30000,
            isReadOnly: false);
    }

    public async Task<GitCommandResult> CreateLocalBranchFromRemoteAsync(
        string repoPath,
        string localBranchName,
        string remoteBranchFullName,
        CancellationToken cancellationToken = default)
    {
        return await _git.RunAsync(
            repoPath,
            ["branch", "--track", localBranchName, remoteBranchFullName],
            cancellationToken,
            timeoutMs: 30000,
            isReadOnly: false);
    }

    public async Task<GitCommandResult> MergeBranchIntoWorktreeAsync(
        string worktreePath,
        string branchName,
        CancellationToken cancellationToken = default)
    {
        return await _git.RunAsync(
            worktreePath,
            ["merge", "--no-edit", branchName],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);
    }

    public async Task<GitCommandResult> DeleteLocalBranchAsync(
        string repoPath,
        string branchName,
        bool force,
        CancellationToken cancellationToken = default)
    {
        return await _git.RunAsync(
            repoPath,
            ["branch", force ? "-D" : "-d", "--", branchName],
            cancellationToken,
            timeoutMs: 30000,
            isReadOnly: false);
    }

    public async Task<GitCommandResult> DeleteRemoteBranchAsync(
        string repoPath,
        string remoteName,
        string shortBranchName,
        CancellationToken cancellationToken = default)
    {
        return await _git.RunAsync(
            repoPath,
            ["push", remoteName, "--delete", shortBranchName],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);
    }

    private async Task<WorktreeInfo> EnrichWorktreeAsync(
        RawWorktreeEntry entry,
        CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(entry.Path);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = entry.Path;
        }

        var shortSha = !string.IsNullOrWhiteSpace(entry.HeadSha) && entry.HeadSha.Length >= 7
            ? entry.HeadSha[..7]
            : entry.HeadSha ?? "-------";

        var branchName = GitWorktreeParser.FormatBranchName(entry.BranchRef, entry.IsDetached, entry.IsBare);
        var exists = Directory.Exists(entry.Path);
        var agentHint = GitWorktreeParser.DetectAgentHint(entry.Path, branchName);

        if (!exists || entry.IsBare)
        {
            return new WorktreeInfo(
                Path: entry.Path,
                Name: name,
                HeadSha: entry.HeadSha,
                ShortSha: shortSha,
                BranchName: branchName,
                IsMain: entry.IsMain,
                IsBare: entry.IsBare,
                IsDetached: entry.IsDetached,
                IsLocked: entry.IsLocked,
                LockReason: entry.LockReason,
                IsPrunable: entry.IsPrunable,
                PruneReason: entry.PruneReason,
                DirectoryExists: exists,
                UpstreamBranch: null,
                AheadCount: 0,
                BehindCount: 0,
                LastCommitSubject: null,
                LastCommitAuthor: null,
                LastCommitDate: null,
                LastModifiedUtc: null,
                AgentHint: agentHint,
                ChangedFiles: [],
                StagedCount: 0,
                ModifiedCount: 0,
                UntrackedCount: 0,
                ConflictCount: 0,
                StatusError: exists ? null : "Directory missing on disk (prunable)");
        }

        var statusTask = _git.RunAsync(
            entry.Path,
            ["status", "--porcelain=v2", "--branch", "--untracked-files=all"],
            cancellationToken);

        var logTask = _git.RunAsync(
            entry.Path,
            ["log", "-1", "--format=%h%x1f%s%x1f%an%x1f%cI"],
            cancellationToken);

        await Task.WhenAll(statusTask, logTask).ConfigureAwait(false);

        var statusResult = statusTask.Result;
        var logResult = logTask.Result;

        ParsedWorktreeStatus parsedStatus;
        string? statusError = null;
        if (statusResult.IsSuccess)
        {
            parsedStatus = GitWorktreeParser.ParseStatusPorcelainV2(statusResult.StandardOutput);
            parsedStatus = await ExpandDirtySubmodulesAsync(entry.Path, parsedStatus, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            parsedStatus = new ParsedWorktreeStatus(branchName, null, 0, 0, []);
            statusError = statusResult.CombinedError;
        }

        string? commitSubject = null;
        string? commitAuthor = null;
        DateTimeOffset? commitDate = null;
        if (logResult.IsSuccess && !string.IsNullOrWhiteSpace(logResult.StandardOutput))
        {
            var parts = logResult.StandardOutput.Trim().Split('\u001f');
            if (parts.Length >= 4)
            {
                if (!string.IsNullOrWhiteSpace(parts[0]))
                {
                    shortSha = parts[0];
                }

                commitSubject = parts[1];
                commitAuthor = parts[2];
                if (DateTimeOffset.TryParse(parts[3], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDate))
                {
                    commitDate = parsedDate;
                }
            }
        }

        var lastModified = ComputeLatestChangeTimestamp(entry.Path, parsedStatus.ChangedFiles, commitDate);

        return new WorktreeInfo(
            Path: entry.Path,
            Name: name,
            HeadSha: entry.HeadSha,
            ShortSha: shortSha,
            BranchName: branchName,
            IsMain: entry.IsMain,
            IsBare: entry.IsBare,
            IsDetached: entry.IsDetached,
            IsLocked: entry.IsLocked,
            LockReason: entry.LockReason,
            IsPrunable: entry.IsPrunable,
            PruneReason: entry.PruneReason,
            DirectoryExists: exists,
            UpstreamBranch: parsedStatus.UpstreamBranch,
            AheadCount: parsedStatus.AheadCount,
            BehindCount: parsedStatus.BehindCount,
            LastCommitSubject: commitSubject,
            LastCommitAuthor: commitAuthor,
            LastCommitDate: commitDate,
            LastModifiedUtc: lastModified,
            AgentHint: agentHint,
            ChangedFiles: parsedStatus.ChangedFiles,
            StagedCount: parsedStatus.StagedCount,
            ModifiedCount: parsedStatus.ModifiedCount,
            UntrackedCount: parsedStatus.UntrackedCount,
            ConflictCount: parsedStatus.ConflictCount,
            StatusError: statusError);
    }

    private const int MaxSubmoduleRecursionDepth = 3;

    private async Task<ParsedWorktreeStatus> ExpandDirtySubmodulesAsync(
        string worktreePath,
        ParsedWorktreeStatus status,
        CancellationToken cancellationToken)
    {
        if (!status.ChangedFiles.Any(f => f.HasSubmoduleDirtyWorkTree))
        {
            return status;
        }

        var expandedFiles = await ExpandFilesRecursivelyAsync(
            repoRootPath: worktreePath,
            submodulePrefix: null,
            files: status.ChangedFiles,
            depth: 0,
            cancellationToken).ConfigureAwait(false);

        return status with { ChangedFiles = expandedFiles };
    }

    private async Task<IReadOnlyList<ChangedFile>> ExpandFilesRecursivelyAsync(
        string repoRootPath,
        string? submodulePrefix,
        IReadOnlyList<ChangedFile> files,
        int depth,
        CancellationToken cancellationToken)
    {
        var results = new List<ChangedFile>(files.Count);

        // Query dirty submodules at this level concurrently while preserving entry ordering.
        var dirtySubmoduleTasks = new Dictionary<int, Task<IReadOnlyList<ChangedFile>>>();
        if (depth < MaxSubmoduleRecursionDepth)
        {
            for (var i = 0; i < files.Count; i++)
            {
                var file = files[i];
                if (!file.HasSubmoduleDirtyWorkTree)
                {
                    continue;
                }

                var normalizedRelPath = file.RelativePath.Replace('\\', '/').TrimEnd('/');
                var submoduleDir = Path.Combine(
                    repoRootPath,
                    normalizedRelPath.Replace('/', Path.DirectorySeparatorChar));

                if (!Directory.Exists(submoduleDir))
                {
                    continue;
                }

                var fullSubmoduleRelPath = string.IsNullOrEmpty(submodulePrefix)
                    ? normalizedRelPath
                    : $"{submodulePrefix}/{normalizedRelPath}";

                dirtySubmoduleTasks[i] = LoadSubmoduleChangedFilesAsync(
                    submoduleDir,
                    fullSubmoduleRelPath,
                    depth + 1,
                    cancellationToken);
            }

            if (dirtySubmoduleTasks.Count > 0)
            {
                await Task.WhenAll(dirtySubmoduleTasks.Values).ConfigureAwait(false);
            }
        }

        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            if (dirtySubmoduleTasks.TryGetValue(i, out var task))
            {
                var innerFiles = task.Result;
                if (innerFiles.Count > 0)
                {
                    var keepPointerEntry = file.IndexStatus != '.'
                        || file.HasSubmoduleCommitChange
                        || file.Kind == ChangedFileKind.Conflicted;

                    if (keepPointerEntry)
                    {
                        results.Add(ApplySubmodulePrefix(file, submodulePrefix));
                    }

                    results.AddRange(innerFiles);
                    continue;
                }
            }

            results.Add(ApplySubmodulePrefix(file, submodulePrefix));
        }

        return results;
    }

    private async Task<IReadOnlyList<ChangedFile>> LoadSubmoduleChangedFilesAsync(
        string submoduleDir,
        string fullSubmoduleRelPath,
        int depth,
        CancellationToken cancellationToken)
    {
        var subStatusResult = await _git.RunAsync(
            submoduleDir,
            ["status", "--porcelain=v2", "--branch", "--untracked-files=all"],
            cancellationToken).ConfigureAwait(false);

        if (!subStatusResult.IsSuccess || string.IsNullOrWhiteSpace(subStatusResult.StandardOutput))
        {
            return [];
        }

        var parsed = GitWorktreeParser.ParseStatusPorcelainV2(subStatusResult.StandardOutput);
        if (parsed.ChangedFiles.Count == 0)
        {
            return [];
        }

        return await ExpandFilesRecursivelyAsync(
            repoRootPath: submoduleDir,
            submodulePrefix: fullSubmoduleRelPath,
            files: parsed.ChangedFiles,
            depth: depth,
            cancellationToken).ConfigureAwait(false);
    }

    private static ChangedFile ApplySubmodulePrefix(ChangedFile file, string? submodulePrefix)
    {
        if (string.IsNullOrEmpty(submodulePrefix))
        {
            return file;
        }

        var normalizedPrefix = submodulePrefix.Replace('\\', '/').TrimEnd('/');
        var relPath = $"{normalizedPrefix}/{file.RelativePath.Replace('\\', '/').TrimStart('/')}";
        var origPath = string.IsNullOrEmpty(file.OriginalPath)
            ? null
            : $"{normalizedPrefix}/{file.OriginalPath.Replace('\\', '/').TrimStart('/')}";

        return file with
        {
            RelativePath = relPath,
            OriginalPath = origPath,
            SubmodulePath = file.SubmodulePath ?? normalizedPrefix
        };
    }

    private static DateTimeOffset? ComputeLatestChangeTimestamp(
        string worktreePath,
        IReadOnlyList<ChangedFile> changedFiles,
        DateTimeOffset? fallbackCommitDate)
    {
        DateTimeOffset? latest = fallbackCommitDate;
        foreach (var file in changedFiles.Take(40))
        {
            try
            {
                var fullPath = Path.Combine(worktreePath, file.RelativePath);
                if (File.Exists(fullPath))
                {
                    var writeTime = new DateTimeOffset(File.GetLastWriteTimeUtc(fullPath), TimeSpan.Zero);
                    if (latest is null || writeTime > latest)
                    {
                        latest = writeTime;
                    }
                }
            }
            catch
            {
                // Ignore transient file access races while agents write files.
            }
        }

        return latest;
    }

    private static async Task<IReadOnlyList<DiffLine>> ReadUntrackedPreviewAsync(
        string repoPath,
        string repoRelativePath,
        string displayRelativePath,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.Combine(repoPath, repoRelativePath);
        if (Directory.Exists(fullPath))
        {
            return [new DiffLine(DiffLineKind.Info, "Untracked directory (select a file inside to preview).")];
        }

        if (!File.Exists(fullPath))
        {
            return [new DiffLine(DiffLineKind.Info, "File no longer exists on disk.")];
        }

        try
        {
            var fileInfo = new FileInfo(fullPath);
            if (fileInfo.Length > 256 * 1024)
            {
                return [new DiffLine(DiffLineKind.Info, $"Untracked file is {fileInfo.Length / 1024} KB (preview skipped for large files).")];
            }

            var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken);
            if (bytes.Take(8000).Any(b => b == 0))
            {
                return [new DiffLine(DiffLineKind.Info, "Binary untracked file (preview unavailable).")];
            }

            var content = Encoding.UTF8.GetString(bytes);
            var rawLines = content.Replace("\r\n", "\n").Split('\n');
            var result = new List<DiffLine>(Math.Min(rawLines.Length + 2, 405))
            {
                new(DiffLineKind.FileHeader, $"+++ {displayRelativePath} (untracked file)")
            };

            const int maxLines = 400;
            for (var i = 0; i < Math.Min(rawLines.Length, maxLines); i++)
            {
                result.Add(new DiffLine(DiffLineKind.Added, "+" + rawLines[i], "", (i + 1).ToString()));
            }

            if (rawLines.Length > maxLines)
            {
                result.Add(new DiffLine(DiffLineKind.Info, $"... truncated ({rawLines.Length - maxLines} more lines)"));
            }

            return result;
        }
        catch (Exception ex)
        {
            return [new DiffLine(DiffLineKind.Info, $"Could not read file: {ex.Message}")];
        }
    }
}
