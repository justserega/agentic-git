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
        CancellationToken cancellationToken = default)
    {
        if (file.Kind == ChangedFileKind.Untracked)
        {
            return await Task.Run(
                () => ReadUntrackedPreviewAsync(worktreePath, file.RelativePath, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        var lines = new List<DiffLine>();

        var hasStaged = file.IndexStatus != '.' && file.IndexStatus != '?';
        var hasUnstaged = file.WorkTreeStatus != '.' && file.WorkTreeStatus != '?';

        if (hasStaged)
        {
            var staged = await _git.RunAsync(
                worktreePath,
                ["diff", "--cached", "--no-color", "--", file.RelativePath],
                cancellationToken).ConfigureAwait(false);

            if (staged.IsSuccess && !string.IsNullOrWhiteSpace(staged.StandardOutput))
            {
                lines.Add(new DiffLine(DiffLineKind.Info, "=== Staged changes (index) ==="));
                lines.AddRange(GitWorktreeParser.ParseDiff(staged.StandardOutput));
            }
        }

        if (hasUnstaged || !hasStaged)
        {
            var unstaged = await _git.RunAsync(
                worktreePath,
                ["diff", "--no-color", "--", file.RelativePath],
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
        CancellationToken cancellationToken = default)
    {
        return await _git.RunAsync(
            worktreePath,
            ["pull"],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);
    }

    public async Task<GitCommandResult> PullLocalBranchAsync(
        string repoPath,
        string branchName,
        string? checkedOutWorktreePath = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(checkedOutWorktreePath) && Directory.Exists(checkedOutWorktreePath))
        {
            return await PullWorktreeAsync(checkedOutWorktreePath, cancellationToken);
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

        // Atomically update remote-tracking ref and fast-forward the non-checked-out local branch.
        return await _git.RunAsync(
            repoPath,
            [
                "fetch",
                remote,
                $"+refs/heads/{remoteBranch}:refs/remotes/{remote}/{remoteBranch}",
                $"refs/heads/{remoteBranch}:refs/heads/{branchName}"
            ],
            cancellationToken,
            timeoutMs: 60000,
            isReadOnly: false);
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

    private async Task<string?> GetDefaultRemoteAsync(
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
            ["diff-tree", "--no-commit-id", "--name-status", "-r", "-m", "--first-parent", "--root", "-M", commitSha],
            cancellationToken).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return [];
        }

        return GitWorktreeParser.ParseCommitNameStatus(result.StandardOutput);
    }

    public async Task<IReadOnlyList<DiffLine>> GetCommitFileDiffAsync(
        string worktreePath,
        string commitSha,
        ChangedFile file,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "show",
            "--no-color",
            "--format=",
            "-m",
            "--first-parent",
            "-M",
            commitSha,
            "--"
        };

        if (!string.IsNullOrEmpty(file.OriginalPath))
        {
            args.Add(file.OriginalPath);
        }

        args.Add(file.RelativePath);

        var result = await _git.RunAsync(worktreePath, args, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return [new DiffLine(DiffLineKind.Info, $"Error loading commit diff: {result.CombinedError}")];
        }

        var lines = GitWorktreeParser.ParseDiff(result.StandardOutput);
        if (lines.Count == 0)
        {
            return [new DiffLine(DiffLineKind.Info, "No textual diff available (binary file or mode-only change).")];
        }

        const int maxDiffLines = 4000;
        if (lines.Count > maxDiffLines)
        {
            var truncated = new List<DiffLine>(maxDiffLines + 1);
            for (var i = 0; i < maxDiffLines; i++)
            {
                truncated.Add(lines[i]);
            }

            truncated.Add(new DiffLine(DiffLineKind.Info, $"... diff truncated ({lines.Count - maxDiffLines} more lines)"));
            return truncated;
        }

        return lines;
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
            ["status", "--porcelain=v2", "--branch", "--untracked-files=normal"],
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
        string worktreePath,
        string relativePath,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.Combine(worktreePath, relativePath);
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
                new(DiffLineKind.FileHeader, $"+++ {relativePath} (untracked file)")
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
