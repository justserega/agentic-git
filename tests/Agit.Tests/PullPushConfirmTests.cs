using Agit.Services;
using Agit.ViewModels;
using Xunit;

namespace Agit.Tests;

public sealed class PullPushConfirmTests
{
    [Fact]
    public void ConfirmActionViewModel_UpdatesButtonAndCommandPreviewWhenRebaseToggled()
    {
        var changedProps = new List<string?>();
        var vm = new ConfirmActionViewModel(
            title: "Pull Branch",
            message: "Pull \"main\" from origin/main?",
            checkboxLabel: "Rebase local commits onto upstream (--rebase)",
            initialCheckboxChecked: false,
            confirmButtonText: "Pull",
            confirmButtonTextFactory: useRebase => useRebase ? "Pull (Rebase)" : "Pull (Merge)",
            commandPreviewFactory: useRebase => useRebase ? "git pull --rebase" : "git pull --no-rebase");

        vm.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        Assert.Equal("Pull (Merge)", vm.ConfirmButtonText);
        Assert.Equal("git pull --no-rebase", vm.CommandPreview);
        Assert.True(vm.HasCommandPreview);

        vm.IsCheckboxChecked = true;

        Assert.Equal("Pull (Rebase)", vm.ConfirmButtonText);
        Assert.Equal("git pull --rebase", vm.CommandPreview);
        Assert.Contains(nameof(ConfirmActionViewModel.ConfirmButtonText), changedProps);
        Assert.Contains(nameof(ConfirmActionViewModel.CommandPreview), changedProps);
    }

    [Fact]
    public async Task ConfirmActionViewModel_PassesCheckboxChoiceToExecuteAndHandlesCancel()
    {
        bool? receivedRebase = null;
        bool? closeResult = null;

        var vm = new ConfirmActionViewModel(
            title: "Pull Branch",
            message: "Pull?",
            checkboxLabel: "Rebase",
            initialCheckboxChecked: true,
            executeAsync: useRebase =>
            {
                receivedRebase = useRebase;
                return Task.FromResult(new ConfirmActionOutcome(true));
            })
        {
            CloseRequested = confirmed => closeResult = confirmed
        };

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.True(receivedRebase);
        Assert.True(closeResult);

        // Also verify Cancel closes with false without invoking executeAsync.
        var executedOnCancel = false;
        var cancelVm = new ConfirmActionViewModel(
            title: "Push Branch",
            message: "Push?",
            commandPreview: "git push",
            executeAsync: _ =>
            {
                executedOnCancel = true;
                return Task.FromResult(new ConfirmActionOutcome(true));
            })
        {
            CloseRequested = confirmed => closeResult = confirmed
        };

        Assert.Equal("git push", cancelVm.CommandPreview);
        Assert.True(cancelVm.HasCommandPreview);

        cancelVm.CancelCommand.Execute(null);
        Assert.False(executedOnCancel);
        Assert.False(closeResult);
    }

    [Fact]
    public void RepositoryStore_PersistsPullUseRebaseAndDefaultsLegacyStateToFalse()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"agit-state-{Guid.NewGuid():N}.json");
        try
        {
            // Legacy state JSON without PullUseRebase field defaults to false.
            File.WriteAllText(tempFile, """
                {
                  "Repositories": [],
                  "LastSelectedRepositoryPath": null,
                  "AutoRefreshEnabled": true,
                  "IsDarkTheme": false,
                  "SchemaVersion": 2
                }
                """);

            var store = new RepositoryStore(tempFile);
            var loadedLegacy = store.Load();
            Assert.False(loadedLegacy.PullUseRebase);

            // Round-trip with PullUseRebase = true.
            var json = System.Text.Json.JsonSerializer.Serialize(
                loadedLegacy with { PullUseRebase = true });
            File.WriteAllText(tempFile, json);

            var loadedUpdated = store.Load();
            Assert.True(loadedUpdated.PullUseRebase);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task GitWorktreeService_IntegrateLocalBranchInMemoryAsync_HandlesFastForwardMergeRebaseAndConflicts()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"agit-inmemory-pull-{Guid.NewGuid():N}");
        var repo = Path.Combine(tempRoot, "repo");
        Directory.CreateDirectory(repo);

        var cli = new GitCliRunner();
        var service = new GitWorktreeService(cli);

        async Task CommitFileAsync(string relativePath, string content, string message)
        {
            await File.WriteAllTextAsync(Path.Combine(repo, relativePath), content);
            Assert.True((await cli.RunAsync(repo, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repo, ["commit", "-m", message], isReadOnly: false)).IsSuccess);
        }

        async Task<string> RevParseAsync(string rev)
        {
            var res = await cli.RunAsync(repo, ["rev-parse", rev]);
            Assert.True(res.IsSuccess, res.CombinedError);
            return res.StandardOutput.Trim();
        }

        try
        {
            Assert.True((await cli.RunAsync(repo, ["init", "-b", "main"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repo, ["config", "user.email", "dev@test.local"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repo, ["config", "user.name", "Dev"], isReadOnly: false)).IsSuccess);

            await CommitFileAsync("base.txt", "base\n", "base commit");

            // Create upstream-clean with a non-conflicting change.
            Assert.True((await cli.RunAsync(repo, ["checkout", "-b", "upstream-clean"], isReadOnly: false)).IsSuccess);
            await CommitFileAsync("remote.txt", "from remote\n", "remote update");
            var upstreamCleanSha = await RevParseAsync("refs/heads/upstream-clean");

            // 1. Branch "ff-branch" sits at base (can fast-forward to upstream-clean).
            Assert.True((await cli.RunAsync(repo, ["branch", "ff-branch", "main"], isReadOnly: false)).IsSuccess);

            // 2. Branch "merge-branch" diverges cleanly from base.
            Assert.True((await cli.RunAsync(repo, ["checkout", "-b", "merge-branch", "main"], isReadOnly: false)).IsSuccess);
            await CommitFileAsync("local-merge.txt", "local merge\n", "local merge work");

            // 3. Branch "rebase-branch" diverges cleanly from base.
            Assert.True((await cli.RunAsync(repo, ["checkout", "-b", "rebase-branch", "main"], isReadOnly: false)).IsSuccess);
            await CommitFileAsync("local-rebase.txt", "local rebase\n", "local rebase work");

            // 4. Branch "conflict-branch" & "upstream-conflict" both edit shared.txt.
            Assert.True((await cli.RunAsync(repo, ["checkout", "-b", "upstream-conflict", "main"], isReadOnly: false)).IsSuccess);
            await CommitFileAsync("shared.txt", "remote version\n", "remote shared edit");

            Assert.True((await cli.RunAsync(repo, ["checkout", "-b", "conflict-branch", "main"], isReadOnly: false)).IsSuccess);
            await CommitFileAsync("shared.txt", "local version\n", "local shared edit");
            var conflictOriginalSha = await RevParseAsync("refs/heads/conflict-branch");

            // Keep working tree checked out on "main" so none of the target branches are checked out.
            Assert.True((await cli.RunAsync(repo, ["checkout", "main"], isReadOnly: false)).IsSuccess);
            var mainHeadBefore = await RevParseAsync("HEAD");

            // --- Test 1: Fast-forward ---
            var ffRes = await service.IntegrateLocalBranchInMemoryAsync(
                repo, "ff-branch", "refs/heads/upstream-clean", "origin/ff-branch", rebase: false);
            Assert.True(ffRes.IsSuccess, ffRes.CombinedError);
            Assert.Equal(upstreamCleanSha, await RevParseAsync("refs/heads/ff-branch"));

            // --- Test 2: In-memory Merge ---
            var mergeRes = await service.IntegrateLocalBranchInMemoryAsync(
                repo, "merge-branch", "refs/heads/upstream-clean", "origin/merge-branch", rebase: false);
            Assert.True(mergeRes.IsSuccess, mergeRes.CombinedError);
            var mergeCommits = await service.GetCommitsAsync(repo, limit: 10, revision: "merge-branch");
            Assert.True(mergeCommits[0].IsMerge);
            Assert.Contains("origin/merge-branch", mergeCommits[0].Subject);
            // Verify both files exist in the resulting tree.
            var mergeTreeFiles = await cli.RunAsync(repo, ["ls-tree", "--name-only", "refs/heads/merge-branch"]);
            Assert.Contains("remote.txt", mergeTreeFiles.StandardOutput);
            Assert.Contains("local-merge.txt", mergeTreeFiles.StandardOutput);

            // --- Test 3: In-memory Rebase ---
            var rebaseRes = await service.IntegrateLocalBranchInMemoryAsync(
                repo, "rebase-branch", "refs/heads/upstream-clean", "origin/rebase-branch", rebase: true);
            Assert.True(rebaseRes.IsSuccess, rebaseRes.CombinedError);
            var rebaseCommits = await service.GetCommitsAsync(repo, limit: 10, revision: "rebase-branch");
            Assert.False(rebaseCommits[0].IsMerge);
            Assert.Equal("local rebase work", rebaseCommits[0].Subject);
            Assert.Equal("remote update", rebaseCommits[1].Subject);
            Assert.Equal("base commit", rebaseCommits[2].Subject);
            var rebaseTreeFiles = await cli.RunAsync(repo, ["ls-tree", "--name-only", "refs/heads/rebase-branch"]);
            Assert.Contains("remote.txt", rebaseTreeFiles.StandardOutput);
            Assert.Contains("local-rebase.txt", rebaseTreeFiles.StandardOutput);

            // --- Test 4: Conflicts fail safely without moving ref ---
            var conflictMergeRes = await service.IntegrateLocalBranchInMemoryAsync(
                repo, "conflict-branch", "refs/heads/upstream-conflict", "origin/conflict-branch", rebase: false);
            Assert.False(conflictMergeRes.IsSuccess);
            Assert.Contains("shared.txt", conflictMergeRes.CombinedError);
            Assert.Equal(conflictOriginalSha, await RevParseAsync("refs/heads/conflict-branch"));

            var conflictRebaseRes = await service.IntegrateLocalBranchInMemoryAsync(
                repo, "conflict-branch", "refs/heads/upstream-conflict", "origin/conflict-branch", rebase: true);
            Assert.False(conflictRebaseRes.IsSuccess);
            Assert.Contains("shared.txt", conflictRebaseRes.CombinedError);
            Assert.Equal(conflictOriginalSha, await RevParseAsync("refs/heads/conflict-branch"));

            // Working tree on main was never touched!
            Assert.Equal(mainHeadBefore, await RevParseAsync("HEAD"));
            Assert.False(File.Exists(Path.Combine(repo, "remote.txt")));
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
                // Best-effort cleanup on Windows.
            }
        }
    }

    [Fact]
    public async Task GitWorktreeService_PullWorktreeAsync_SupportsMergeAndRebaseModes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"agit-pull-modes-{Guid.NewGuid():N}");
        var localMerge = Path.Combine(tempRoot, "local-merge");
        var localRebase = Path.Combine(tempRoot, "local-rebase");

        var cli = new GitCliRunner();
        var service = new GitWorktreeService(cli);

        async Task SetupDivergedRepoAsync(string repoPath, string localFile, string localMessage)
        {
            Directory.CreateDirectory(repoPath);
            Assert.True((await cli.RunAsync(repoPath, ["init", "-b", "main"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repoPath, ["config", "user.email", "dev@test.local"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repoPath, ["config", "user.name", "Dev"], isReadOnly: false)).IsSuccess);

            await File.WriteAllTextAsync(Path.Combine(repoPath, "base.txt"), "base\n");
            Assert.True((await cli.RunAsync(repoPath, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repoPath, ["commit", "-m", "base commit"], isReadOnly: false)).IsSuccess);

            // Create an "upstream" branch with a diverged commit.
            Assert.True((await cli.RunAsync(repoPath, ["checkout", "-b", "upstream"], isReadOnly: false)).IsSuccess);
            await File.WriteAllTextAsync(Path.Combine(repoPath, "remote.txt"), "remote change\n");
            Assert.True((await cli.RunAsync(repoPath, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repoPath, ["commit", "-m", "remote update"], isReadOnly: false)).IsSuccess);

            // Switch back to main, configure local upstream tracking, and add a local commit.
            Assert.True((await cli.RunAsync(repoPath, ["checkout", "main"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repoPath, ["config", "branch.main.remote", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repoPath, ["config", "branch.main.merge", "refs/heads/upstream"], isReadOnly: false)).IsSuccess);

            await File.WriteAllTextAsync(Path.Combine(repoPath, localFile), "local change\n");
            Assert.True((await cli.RunAsync(repoPath, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(repoPath, ["commit", "-m", localMessage], isReadOnly: false)).IsSuccess);
        }

        try
        {
            await SetupDivergedRepoAsync(localMerge, "local-merge.txt", "local work merge");
            await SetupDivergedRepoAsync(localRebase, "local-rebase.txt", "local work rebase");

            // 1. Pull with rebase: false -> creates a merge commit.
            var mergePull = await service.PullWorktreeAsync(localMerge, rebase: false);
            Assert.True(mergePull.IsSuccess, mergePull.CombinedError);
            var mergeCommits = await service.GetCommitsAsync(localMerge, limit: 10);
            Assert.True(mergeCommits[0].IsMerge);

            // 2. Pull with rebase: true -> replays local commit linearly on top of remote update (no merge commit).
            var rebasePull = await service.PullWorktreeAsync(localRebase, rebase: true);
            Assert.True(rebasePull.IsSuccess, rebasePull.CombinedError);
            var rebaseCommits = await service.GetCommitsAsync(localRebase, limit: 10);
            Assert.False(rebaseCommits[0].IsMerge);
            Assert.Equal("local work rebase", rebaseCommits[0].Subject);
            Assert.Equal("remote update", rebaseCommits[1].Subject);
            Assert.Equal("base commit", rebaseCommits[2].Subject);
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
                // Best-effort cleanup on Windows.
            }
        }
    }
}
