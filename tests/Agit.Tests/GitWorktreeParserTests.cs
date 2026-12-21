using Agit.Models;
using Agit.Services;
using Agit.ViewModels;
using Xunit;

namespace Agit.Tests;

public sealed class GitWorktreeParserTests
{
    [Fact]
    public void ParseWorktreeListPorcelain_ParsesMainLinkedLockedDetachedAndPrunable()
    {
        const string sample = """
            worktree D:/Projects/my-app
            HEAD 1111111222222233333334444444555555566666
            branch refs/heads/main

            worktree D:/Projects/my-app-worktrees/claude-refactor
            HEAD aaaaaaa222222233333334444444555555566666
            branch refs/heads/claude/refactor-auth
            locked working on auth

            worktree D:/Projects/my-app-worktrees/detached-exp
            HEAD bbbbbbb222222233333334444444555555566666
            detached
            prunable gitdir file points to non-existent location
            """;

        var entries = GitWorktreeParser.ParseWorktreeListPorcelain(sample);

        Assert.Equal(3, entries.Count);

        Assert.True(entries[0].IsMain);
        Assert.Equal("refs/heads/main", entries[0].BranchRef);
        Assert.False(entries[0].IsLocked);

        Assert.False(entries[1].IsMain);
        Assert.Equal("refs/heads/claude/refactor-auth", entries[1].BranchRef);
        Assert.True(entries[1].IsLocked);
        Assert.Equal("working on auth", entries[1].LockReason);

        Assert.False(entries[2].IsMain);
        Assert.True(entries[2].IsDetached);
        Assert.True(entries[2].IsPrunable);
        Assert.Contains("non-existent", entries[2].PruneReason);
    }

    [Fact]
    public void ParseStatusPorcelainV2_ParsesBranchAheadBehindAndAllFileKinds()
    {
        const string sample = """
            # branch.oid 1234567890abcdef
            # branch.head agent/payments
            # branch.upstream origin/agent/payments
            # branch.ab +3 -1
            1 .M N... 100644 100644 100644 aaa bbb src/My File With Spaces.cs
            1 A. N... 000000 100644 100644 000 ccc src/NewFile.cs
            1 MM N... 100644 100644 100644 aaa ddd src/BothChanged.cs
            2 R. N... 100644 100644 100644 aaa eee R100 src/Renamed.cs	src/OldName.cs
            u UU N... 100644 100644 100644 100644 aaa bbb ccc src/Conflict.cs
            ? docs/agent notes.md
            """;

        var status = GitWorktreeParser.ParseStatusPorcelainV2(sample);

        Assert.Equal("agent/payments", status.BranchName);
        Assert.Equal("origin/agent/payments", status.UpstreamBranch);
        Assert.Equal(3, status.AheadCount);
        Assert.Equal(1, status.BehindCount);
        Assert.Equal(6, status.ChangedFiles.Count);

        Assert.Equal("src/My File With Spaces.cs", status.ChangedFiles[0].RelativePath);
        Assert.Equal(ChangedFileKind.Modified, status.ChangedFiles[0].Kind);

        Assert.Equal(ChangedFileKind.Added, status.ChangedFiles[1].Kind);
        Assert.Equal(ChangedFileKind.StagedAndModified, status.ChangedFiles[2].Kind);

        Assert.Equal(ChangedFileKind.Renamed, status.ChangedFiles[3].Kind);
        Assert.Equal("src/OldName.cs", status.ChangedFiles[3].OriginalPath);

        Assert.Equal(ChangedFileKind.Conflicted, status.ChangedFiles[4].Kind);
        Assert.Equal(1, status.ConflictCount);

        Assert.Equal(ChangedFileKind.Untracked, status.ChangedFiles[5].Kind);
        Assert.Equal("docs/agent notes.md", status.ChangedFiles[5].RelativePath);
        Assert.Equal(1, status.UntrackedCount);
    }

    [Fact]
    public void ParseDiff_TracksOldAndNewLineNumbers()
    {
        const string diff = """
            diff --git a/Program.cs b/Program.cs
            index 1111111..2222222 100644
            --- a/Program.cs
            +++ b/Program.cs
            @@ -10,3 +10,4 @@
             var a = 1;
            -var b = 2;
            +var b = 3;
            +var c = 4;
             return a + b;
            """;

        var lines = GitWorktreeParser.ParseDiff(diff);

        Assert.Contains(lines, l => l.Kind == DiffLineKind.HunkHeader && l.Text.StartsWith("@@ -10,3 +10,4 @@"));
        Assert.Contains(lines, l => l.Kind == DiffLineKind.Removed && l.OldLineNumber == "11" && l.Text == "-var b = 2;");
        Assert.Contains(lines, l => l.Kind == DiffLineKind.Added && l.NewLineNumber == "11" && l.Text == "+var b = 3;");
        Assert.Contains(lines, l => l.Kind == DiffLineKind.Added && l.NewLineNumber == "12" && l.Text == "+var c = 4;");
    }

    [Theory]
    [InlineData(@"D:\Projects\repo\.claude\worktrees\fix-1", "fix-1", "Claude")]
    [InlineData(@"D:\Projects\repo-wt\task", "cursor/ui-polish", "Cursor")]
    [InlineData(@"D:\Projects\repo-wt\codex-run", "feat/x", "Codex")]
    [InlineData(@"D:\Projects\repo", "main", null)]
    public void DetectAgentHint_MatchesExpectedAgent(string path, string branch, string? expected)
    {
        var hint = GitWorktreeParser.DetectAgentHint(path, branch);
        Assert.Equal(expected, hint);
    }

    [Fact]
    public void ParseCommitDetails_ExtractsAuthorCommitterCherryPickAndTrailers()
    {
        var showOutput = string.Join(
            "\u001f",
            "1111111222222233333334444444555555566666",
            "1111111",
            "aaaaaaa222222233333334444444555555566666",
            "0000000111111122222223333333444444455555",
            "Alice Original",
            "alice@example.com",
            "2026-12-20T10:00:00+00:00",
            "Bob CherryPicker",
            "bob@example.com",
            "2026-12-21T14:30:00+07:00",
            "G",
            "Bob CherryPicker <bob@example.com>",
            "ABCD1234",
            "HEAD -> refs/heads/release, refs/remotes/origin/release",
            "Fix race condition in worktree refresh",
            "Detailed explanation here.\n\nCo-authored-by: Claude <claude@anthropic.com>\n(cherry picked from commit 9999999888888877777776666666555555544444)");

        const string diffStat = " 3 files changed, 42 insertions(+), 7 deletions(-)\n";
        const string branches = "* release\n  remotes/origin/release\n  remotes/origin/HEAD -> origin/main\n";

        var details = GitWorktreeParser.ParseCommitDetails(showOutput, diffStat, branches);

        Assert.NotNull(details);
        Assert.Equal("Alice Original", details.AuthorName);
        Assert.Equal("Bob CherryPicker", details.CommitterName);
        Assert.True(details.CommitterDiffersFromAuthor);
        Assert.True(details.IsCherryPick);
        Assert.Equal("9999999888888877777776666666555555544444", details.CherryPickedFromSha);
        Assert.True(details.HasSignature);
        Assert.Equal("G", details.SignatureStatus);
        Assert.Contains(details.Trailers, t => t.StartsWith("Co-authored-by:"));
        Assert.Equal("3 files changed, 42 insertions(+), 7 deletions(-)", details.DiffStatSummary);
        Assert.Equal(2, details.ContainedInBranches.Count);
        Assert.Contains("release", details.ContainedInBranches);
        Assert.Contains("remotes/origin/release", details.ContainedInBranches);
    }

    [Fact]
    public void ParseDecoration_ClassifiesHeadLocalRemoteTagAndSkipsRemoteHead()
    {
        var head = GitWorktreeParser.ParseDecoration("HEAD -> refs/heads/feature/test");
        Assert.NotNull(head);
        Assert.Equal("feature/test", head.Label);
        Assert.Equal(CommitDecorationKind.HeadBranch, head.Kind);

        var remote = GitWorktreeParser.ParseDecoration("refs/remotes/origin/feature/test");
        Assert.NotNull(remote);
        Assert.Equal("origin/feature/test", remote.Label);
        Assert.Equal(CommitDecorationKind.RemoteBranch, remote.Kind);

        Assert.Null(GitWorktreeParser.ParseDecoration("refs/remotes/origin/HEAD"));

        var tag = GitWorktreeParser.ParseDecoration("tag: refs/tags/v1.2.0");
        Assert.NotNull(tag);
        Assert.Equal("v1.2.0", tag.Label);
        Assert.Equal(CommitDecorationKind.Tag, tag.Kind);

        var local = GitWorktreeParser.ParseDecoration("refs/heads/develop");
        Assert.NotNull(local);
        Assert.Equal("develop", local.Label);
        Assert.Equal(CommitDecorationKind.LocalBranch, local.Kind);
    }

    [Fact]
    public void CommitGraphBuilder_LaysOutMergeBranchAndConvergesOnCommonParent()
    {
        var commits = new List<CommitEntry>
        {
            new("m1", "m1", "Merge feat into main", "Alice", null, [new CommitDecoration("main", CommitDecorationKind.HeadBranch)], ParentShas: ["c2", "f1"]),
            new("f1", "f1", "Feature work", "Bob", null, [], ParentShas: ["c1"]),
            new("c2", "c2", "Main work", "Alice", null, [], ParentShas: ["c1"]),
            new("c1", "c1", "Base commit", "Alice", null, [], ParentShas: [])
        };

        var rows = CommitGraphBuilder.Build(commits);

        Assert.Equal(4, rows.Count);
        Assert.Equal(2, rows[0].MaxLaneCount);

        // Merge commit sits on lane 0 and opens a branch edge to lane 1 for parent f1.
        Assert.Equal(0, rows[0].CommitLane);
        Assert.True(rows[0].IsMerge);
        Assert.Contains(rows[0].BottomEdges, e => e.FromLane == 0 && e.ToLane == 0);
        Assert.Contains(rows[0].BottomEdges, e => e.FromLane == 0 && e.ToLane == 1);

        // Feature commit sits on lane 1 while lane 0 passes straight through.
        Assert.Equal(1, rows[1].CommitLane);
        Assert.Contains(rows[1].TopEdges, e => e.FromLane == 0 && e.ToLane == 0);
        Assert.Contains(rows[1].BottomEdges, e => e.FromLane == 0 && e.ToLane == 0);

        // Main commit sits on lane 0 and converges into c1 which lane 1 already expects.
        Assert.Equal(0, rows[2].CommitLane);

        // Base commit c1 terminates cleanly with no outgoing bottom edges.
        Assert.Empty(rows[3].BottomEdges);
    }

    [Fact]
    public void ChangedFileTree_CompactsSingleFolderChainsAndSortsFoldersFirst()
    {
        var files = new[]
        {
            new ChangedFileViewModel(new ChangedFile("README.md", null, '.', 'M', ChangedFileKind.Modified)),
            new ChangedFileViewModel(new ChangedFile("src/Agit/Views/MainWindow.axaml", null, '.', 'M', ChangedFileKind.Modified)),
            new ChangedFileViewModel(new ChangedFile("src/Agit/Models/WorktreeInfo.cs", null, 'A', '.', ChangedFileKind.Added)),
            new ChangedFileViewModel(new ChangedFile("src/Agit/Models/CommitEntry.cs", null, 'A', '.', ChangedFileKind.Added)),
            new ChangedFileViewModel(new ChangedFile("docs/guides/setup/intro.md", null, '?', '?', ChangedFileKind.Untracked))
        };

        var tree = ChangedFileTreeNodeViewModel.BuildTree(files);

        // Top level: compacted "docs/guides/setup", compacted "src/Agit", then root file "README.md"
        Assert.Equal(3, tree.Count);

        Assert.True(tree[0].IsDirectory);
        Assert.Equal("docs/guides/setup", tree[0].Name);
        Assert.Equal(1, tree[0].FileCount);
        Assert.Equal("intro.md", Assert.Single(tree[0].Children).Name);

        Assert.True(tree[1].IsDirectory);
        Assert.Equal("src/Agit", tree[1].Name);
        Assert.Equal(3, tree[1].FileCount);
        Assert.Equal(2, tree[1].Children.Count);
        Assert.Equal("Models", tree[1].Children[0].Name);
        Assert.Equal(2, tree[1].Children[0].FileCount);
        Assert.Equal("Views", tree[1].Children[1].Name);

        Assert.True(tree[2].IsFile);
        Assert.Equal("README.md", tree[2].Name);
    }

    [Fact]
    public void ParseLocalBranches_ParsesUpstreamAheadBehindAndGone()
    {
        var sample = string.Join(
            "\u001e",
            "main\u001fa1b2c3d\u001fInitial setup\u001fAlice\u001f2026-12-20T10:00:00+00:00\u001forigin/main\u001f[ahead 2, behind 1]",
            "feat/old\u001f9876543\u001fWIP branch\u001fBob\u001f2026-12-19T10:00:00+00:00\u001forigin/feat/old\u001f[gone]");

        var branches = GitWorktreeParser.ParseLocalBranches(sample);

        Assert.Equal(2, branches.Count);
        Assert.Equal("main", branches[0].Name);
        Assert.Equal("origin/main", branches[0].UpstreamBranch);
        Assert.Equal(2, branches[0].AheadCount);
        Assert.Equal(1, branches[0].BehindCount);
        Assert.False(branches[0].IsUpstreamGone);

        Assert.Equal("feat/old", branches[1].Name);
        Assert.True(branches[1].IsUpstreamGone);
    }

    [Fact]
    public void ParseCommitNameStatus_ParsesAddedModifiedDeletedAndRenamed()
    {
        const string sample = """
            A	src/Added.cs
            M	src/Modified.cs
            D	src/Deleted.cs
            R100	src/Old.cs	src/New.cs
            """;

        var files = GitWorktreeParser.ParseCommitNameStatus(sample);

        Assert.Equal(4, files.Count);
        Assert.Equal(ChangedFileKind.Added, files[0].Kind);
        Assert.Equal(ChangedFileKind.Modified, files[1].Kind);
        Assert.Equal(ChangedFileKind.Deleted, files[2].Kind);
        Assert.Equal(ChangedFileKind.Renamed, files[3].Kind);
        Assert.Equal("src/Old.cs", files[3].OriginalPath);
        Assert.Equal("src/New.cs", files[3].RelativePath);
    }

    [Fact]
    public async Task GitWorktreeService_ListsRealWorktreesAndDetectsChanges()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"agit-test-{Guid.NewGuid():N}");
        var mainRepo = Path.Combine(tempRoot, "repo");
        var linkedWt = Path.Combine(tempRoot, "wt-claude-feature");
        Directory.CreateDirectory(mainRepo);

        var cli = new GitCliRunner();
        var service = new GitWorktreeService(cli);

        try
        {
            Assert.True((await cli.RunAsync(mainRepo, ["init", "-b", "main"])).IsSuccess);
            Assert.True((await cli.RunAsync(mainRepo, ["config", "user.email", "test@agit.local"])).IsSuccess);
            Assert.True((await cli.RunAsync(mainRepo, ["config", "user.name", "Agit Test"])).IsSuccess);

            await File.WriteAllTextAsync(Path.Combine(mainRepo, "README.md"), "# Test\n");
            Assert.True((await cli.RunAsync(mainRepo, ["add", "."])).IsSuccess);
            Assert.True((await cli.RunAsync(mainRepo, ["commit", "-m", "Initial commit"])).IsSuccess);

            var addRes = await service.AddWorktreeAsync(mainRepo, linkedWt, "claude/test-branch", createNewBranch: true, baseRef: "main");
            Assert.True(addRes.IsSuccess, addRes.CombinedError);

            // Create an untracked file and modify README in linked worktree
            await File.WriteAllTextAsync(Path.Combine(linkedWt, "README.md"), "# Test\nUpdated by agent\n");
            await File.WriteAllTextAsync(Path.Combine(linkedWt, "agent.txt"), "hello\n");

            var worktrees = await service.GetWorktreesAsync(mainRepo);
            Assert.Equal(2, worktrees.Count);

            var mainInfo = Assert.Single(worktrees, w => w.IsMain);
            Assert.Equal("main", mainInfo.BranchName);
            Assert.False(mainInfo.IsDirty);

            var linkedInfo = Assert.Single(worktrees, w => !w.IsMain);
            Assert.Equal("claude/test-branch", linkedInfo.BranchName);
            Assert.Equal("Claude", linkedInfo.AgentHint);
            Assert.True(linkedInfo.IsDirty);
            Assert.Equal(2, linkedInfo.TotalChanges);

            var readmeChange = Assert.Single(linkedInfo.ChangedFiles, f => f.RelativePath == "README.md");
            var diffLines = await service.GetFileDiffAsync(linkedInfo.Path, readmeChange);
            Assert.Contains(diffLines, l => l.Kind == DiffLineKind.Added && l.Text.Contains("Updated by agent"));

            var mainVm = new WorktreeItemViewModel(mainInfo, mainRepo, "repo");
            Assert.Equal("main - main", mainVm.SidebarLabel);

            var linkedVm = new WorktreeItemViewModel(linkedInfo, mainRepo, "repo");
            Assert.Equal("wt-claude-feature - claude/test-branch", linkedVm.SidebarLabel);

            // Verify commit history, commit files, and commit diff on the worktree
            var commits = await service.GetCommitsAsync(linkedWt);
            var initialCommit = Assert.Single(commits);
            Assert.Equal("Initial commit", initialCommit.Subject);
            Assert.Equal("Agit Test", initialCommit.Author);

            var commitFiles = await service.GetCommitFilesAsync(linkedWt, initialCommit.FullSha);
            var addedReadme = Assert.Single(commitFiles);
            Assert.Equal("README.md", addedReadme.RelativePath);
            Assert.Equal(ChangedFileKind.Added, addedReadme.Kind);

            var commitDiff = await service.GetCommitFileDiffAsync(linkedWt, initialCommit.FullSha, addedReadme);
            Assert.Contains(commitDiff, l => l.Kind == DiffLineKind.Added && l.Text.Contains("# Test"));

            // Create a non-checked-out local branch and inspect its commits from mainRepo
            Assert.True((await cli.RunAsync(mainRepo, ["branch", "feature/unmounted"])).IsSuccess);
            var localBranches = await service.GetLocalBranchesAsync(mainRepo);
            Assert.Contains(localBranches, b => b.Name == "main");
            Assert.Contains(localBranches, b => b.Name == "claude/test-branch");
            Assert.Contains(localBranches, b => b.Name == "feature/unmounted");

            var branchCommits = await service.GetCommitsAsync(mainRepo, revision: "feature/unmounted");
            Assert.Single(branchCommits, c => c.Subject == "Initial commit");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp folder on Windows.
            }
        }
    }

    [Fact]
    public async Task GitWorktreeService_DetectsIncomingCommitsAndPullsWorktreeAndLocalBranch()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"agit-pull-test-{Guid.NewGuid():N}");
        var bareRemote = Path.Combine(tempRoot, "remote.git");
        var repoA = Path.Combine(tempRoot, "repoA");
        var repoB = Path.Combine(tempRoot, "repoB");
        Directory.CreateDirectory(bareRemote);
        Directory.CreateDirectory(repoA);

        var cli = new GitCliRunner();
        var service = new GitWorktreeService(cli);

        try
        {
            Assert.True((await cli.RunAsync(bareRemote, ["init", "--bare", "-b", "main"])).IsSuccess);
            Assert.True((await cli.RunAsync(repoA, ["init", "-b", "main"])).IsSuccess);
            Assert.True((await cli.RunAsync(repoA, ["config", "user.email", "a@agit.local"])).IsSuccess);
            Assert.True((await cli.RunAsync(repoA, ["config", "user.name", "Alice"])).IsSuccess);
            Assert.True((await cli.RunAsync(repoA, ["remote", "add", "origin", bareRemote])).IsSuccess);

            await File.WriteAllTextAsync(Path.Combine(repoA, "file.txt"), "v1\n");
            Assert.True((await cli.RunAsync(repoA, ["add", "."])).IsSuccess);
            Assert.True((await cli.RunAsync(repoA, ["commit", "-m", "v1"])).IsSuccess);
            var pushMainRes = await cli.RunAsync(repoA, ["push", "-u", "origin", "main"], isReadOnly: false);
            Assert.True(pushMainRes.IsSuccess, pushMainRes.CombinedError);

            // Create a second tracking branch "dev" and push it, while keeping repoA on "main"
            Assert.True((await cli.RunAsync(repoA, ["branch", "dev", "main"])).IsSuccess);
            Assert.True((await cli.RunAsync(repoA, ["push", "-u", "origin", "dev"])).IsSuccess);

            // Clone into repoB and push new commits to both main and dev
            Assert.True((await cli.RunAsync(tempRoot, ["clone", bareRemote, repoB])).IsSuccess);
            Assert.True((await cli.RunAsync(repoB, ["config", "user.email", "b@agit.local"])).IsSuccess);
            Assert.True((await cli.RunAsync(repoB, ["config", "user.name", "Bob"])).IsSuccess);

            await File.WriteAllTextAsync(Path.Combine(repoB, "file.txt"), "v2 from remote\n");
            Assert.True((await cli.RunAsync(repoB, ["add", "."])).IsSuccess);
            Assert.True((await cli.RunAsync(repoB, ["commit", "-m", "Remote main update"])).IsSuccess);
            Assert.True((await cli.RunAsync(repoB, ["push", "origin", "main"])).IsSuccess);

            Assert.True((await cli.RunAsync(repoB, ["checkout", "-b", "dev", "origin/dev"])).IsSuccess);
            await File.WriteAllTextAsync(Path.Combine(repoB, "dev.txt"), "dev change\n");
            Assert.True((await cli.RunAsync(repoB, ["add", "."])).IsSuccess);
            Assert.True((await cli.RunAsync(repoB, ["commit", "-m", "Remote dev update"])).IsSuccess);
            Assert.True((await cli.RunAsync(repoB, ["push", "origin", "dev"])).IsSuccess);

            // Fetch in repoA and verify incoming commits are detected on both main (worktree) and dev (non-checked-out local branch)
            var fetchRes = await service.FetchAsync(repoA);
            Assert.True(fetchRes.IsSuccess, fetchRes.CombinedError);

            var worktrees = await service.GetWorktreesAsync(repoA);
            var mainWt = Assert.Single(worktrees);
            Assert.Equal(1, mainWt.BehindCount);
            Assert.Equal("origin/main", mainWt.UpstreamBranch);

            var incomingMain = await service.GetIncomingCommitsAsync(repoA, "HEAD", "origin/main");
            var incomingMainCommit = Assert.Single(incomingMain);
            Assert.True(incomingMainCommit.IsIncoming);
            Assert.Equal("Remote main update", incomingMainCommit.Subject);

            var branches = await service.GetLocalBranchesAsync(repoA);
            var devBranch = Assert.Single(branches, b => b.Name == "dev");
            Assert.Equal(1, devBranch.BehindCount);

            var incomingDev = await service.GetIncomingCommitsAsync(repoA, "dev", "origin/dev");
            Assert.Single(incomingDev, c => c.IsIncoming && c.Subject == "Remote dev update");

            // Pull worktree (main)
            var pullWtRes = await service.PullWorktreeAsync(repoA);
            Assert.True(pullWtRes.IsSuccess, pullWtRes.CombinedError);

            var worktreesAfter = await service.GetWorktreesAsync(repoA);
            Assert.Equal(0, Assert.Single(worktreesAfter).BehindCount);

            // Pull non-checked-out local branch (dev) without switching branches
            var pullDevRes = await service.PullLocalBranchAsync(repoA, "dev", checkedOutWorktreePath: null);
            Assert.True(pullDevRes.IsSuccess, pullDevRes.CombinedError);

            var branchesAfter = await service.GetLocalBranchesAsync(repoA);
            Assert.Equal(0, Assert.Single(branchesAfter, b => b.Name == "dev").BehindCount);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp folder on Windows.
            }
        }
    }

    [Fact]
    public async Task LocalBranchCheckoutMergeAndDeleteInWorktrees()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "agit-branch-ops-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            var mainRepo = Path.Combine(tempRoot, "repo");
            var wt1 = Path.Combine(tempRoot, "wt1");
            Directory.CreateDirectory(mainRepo);

            var runner = new GitCliRunner();
            var service = new GitWorktreeService(runner);

            Assert.True((await runner.RunAsync(mainRepo, ["init", "-b", "main"], isReadOnly: false)).IsSuccess);
            Assert.True((await runner.RunAsync(mainRepo, ["config", "user.email", "test@agit.local"], isReadOnly: false)).IsSuccess);
            Assert.True((await runner.RunAsync(mainRepo, ["config", "user.name", "Agit Test"], isReadOnly: false)).IsSuccess);

            File.WriteAllText(Path.Combine(mainRepo, "base.txt"), "base\n");
            Assert.True((await runner.RunAsync(mainRepo, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await runner.RunAsync(mainRepo, ["commit", "-m", "initial"], isReadOnly: false)).IsSuccess);

            // Create feature branch with a commit
            Assert.True((await runner.RunAsync(mainRepo, ["checkout", "-b", "feat/demo"], isReadOnly: false)).IsSuccess);
            File.WriteAllText(Path.Combine(mainRepo, "feat.txt"), "feature\n");
            Assert.True((await runner.RunAsync(mainRepo, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await runner.RunAsync(mainRepo, ["commit", "-m", "add feature"], isReadOnly: false)).IsSuccess);

            // Create an unmerged scratch branch
            Assert.True((await runner.RunAsync(mainRepo, ["checkout", "-b", "scratch", "main"], isReadOnly: false)).IsSuccess);
            File.WriteAllText(Path.Combine(mainRepo, "scratch.txt"), "scratch\n");
            Assert.True((await runner.RunAsync(mainRepo, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await runner.RunAsync(mainRepo, ["commit", "-m", "scratch commit"], isReadOnly: false)).IsSuccess);

            // Return mainRepo to main and create wt1 on a new branch wt-branch
            Assert.True((await runner.RunAsync(mainRepo, ["checkout", "main"], isReadOnly: false)).IsSuccess);
            Assert.True((await service.AddWorktreeAsync(mainRepo, wt1, "wt-branch", createNewBranch: true, baseRef: "main")).IsSuccess);

            // 1. Checkout feat/demo inside wt1
            var checkoutRes = await service.CheckoutBranchInWorktreeAsync(wt1, "feat/demo");
            Assert.True(checkoutRes.IsSuccess, checkoutRes.CombinedError);
            var wtsAfterCheckout = await service.GetWorktreesAsync(mainRepo);
            var wt1Canonical = Path.GetFullPath((await runner.RunAsync(wt1, ["rev-parse", "--show-toplevel"])).StandardOutput.Trim());
            var wt1Info = Assert.Single(wtsAfterCheckout, w => w.Path.Equals(wt1Canonical, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("feat/demo", wt1Info.BranchName);

            // 2. Merge feat/demo into mainRepo
            var mergeRes = await service.MergeBranchIntoWorktreeAsync(mainRepo, "feat/demo");
            Assert.True(mergeRes.IsSuccess, mergeRes.CombinedError);
            Assert.True(File.Exists(Path.Combine(mainRepo, "feat.txt")));

            // 3. Switch wt1 back to wt-branch so feat/demo is free to delete
            Assert.True((await service.CheckoutBranchInWorktreeAsync(wt1, "wt-branch")).IsSuccess);

            // 4. Safe delete merged feat/demo succeeds
            var delMerged = await service.DeleteLocalBranchAsync(mainRepo, "feat/demo", force: false);
            Assert.True(delMerged.IsSuccess, delMerged.CombinedError);

            // 5. Safe delete unmerged scratch fails, force delete succeeds
            var delUnmergedSafe = await service.DeleteLocalBranchAsync(mainRepo, "scratch", force: false);
            Assert.False(delUnmergedSafe.IsSuccess);
            Assert.Contains("not fully merged", delUnmergedSafe.CombinedError, StringComparison.OrdinalIgnoreCase);

            var delUnmergedForce = await service.DeleteLocalBranchAsync(mainRepo, "scratch", force: true);
            Assert.True(delUnmergedForce.IsSuccess, delUnmergedForce.CombinedError);

            var remainingBranches = await service.GetLocalBranchesAsync(mainRepo);
            Assert.DoesNotContain(remainingBranches, b => b.Name == "feat/demo");
            Assert.DoesNotContain(remainingBranches, b => b.Name == "scratch");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp folder on Windows.
            }
        }
    }
}
