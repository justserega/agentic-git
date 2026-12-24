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

    [Fact]
    public async Task ConfirmActionViewModel_SecondaryCheckboxUpdatesPreviewAndPassesBothChoices()
    {
        (bool primary, bool secondary)? captured = null;
        var vm = new ConfirmActionViewModel(
            title: "Pull Branch",
            message: "Pull?",
            checkboxLabel: "Rebase",
            initialCheckboxChecked: false,
            secondaryCheckboxLabel: "Update submodules",
            initialSecondaryCheckboxChecked: false,
            commandPreviewFactory2: (useRebase, updateSubmodules) =>
            {
                var pullCmd = useRebase ? "git pull --rebase" : "git pull --no-rebase";
                return updateSubmodules ? $"{pullCmd} && git submodule update --recursive" : pullCmd;
            },
            executeWithSecondaryAsync: (useRebase, updateSubmodules) =>
            {
                captured = (useRebase, updateSubmodules);
                return Task.FromResult(new ConfirmActionOutcome(true));
            });

        Assert.True(vm.HasSecondaryCheckbox);
        Assert.Equal("git pull --no-rebase", vm.CommandPreview);

        vm.IsSecondaryCheckboxChecked = true;
        Assert.Equal("git pull --no-rebase && git submodule update --recursive", vm.CommandPreview);

        vm.IsCheckboxChecked = true;
        Assert.Equal("git pull --rebase && git submodule update --recursive", vm.CommandPreview);

        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal((true, true), captured);
    }

    [Fact]
    public void RepositoryStore_PersistsPullUpdateSubmodulesAndDefaultsLegacyStateToFalse()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"agit-state-submod-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, """
                {
                  "Repositories": [],
                  "LastSelectedRepositoryPath": null,
                  "AutoRefreshEnabled": true,
                  "IsDarkTheme": false,
                  "SchemaVersion": 2,
                  "PullUseRebase": true
                }
                """);

            var store = new RepositoryStore(tempFile);
            var loadedLegacy = store.Load();
            Assert.True(loadedLegacy.PullUseRebase);
            Assert.False(loadedLegacy.PullUpdateSubmodules);

            var json = System.Text.Json.JsonSerializer.Serialize(
                loadedLegacy with { PullUpdateSubmodules = true });
            File.WriteAllText(tempFile, json);

            var loadedUpdated = store.Load();
            Assert.True(loadedUpdated.PullUpdateSubmodules);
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
    public void GitWorktreeService_ParseSubmoduleStatus_ParsesAllStatesAndPathsWithSpaces()
    {
        const string sample = """
             1111111111111111111111111111111111111111 libs/core (v1.0.0)
            -2222222222222222222222222222222222222222 libs/uninit
            +3333333333333333333333333333333333333333 third party/my lib (heads/main)
            U4444444444444444444444444444444444444444 libs/conflict
            """;

        var parsed = GitWorktreeService.ParseSubmoduleStatus(sample);
        Assert.Equal(4, parsed.Count);

        Assert.Equal("libs/core", parsed[0].Path);
        Assert.True(parsed[0].IsUpToDate);
        Assert.Equal("up to date", parsed[0].StatusLabel);
        Assert.Equal("v1.0.0", parsed[0].Describe);

        Assert.Equal("libs/uninit", parsed[1].Path);
        Assert.True(parsed[1].IsUninitialized);
        Assert.Equal("uninitialized", parsed[1].StatusLabel);
        Assert.Null(parsed[1].Describe);

        Assert.Equal("third party/my lib", parsed[2].Path);
        Assert.True(parsed[2].IsOutOfSync);
        Assert.Equal("out of sync", parsed[2].StatusLabel);
        Assert.Equal("heads/main", parsed[2].Describe);

        Assert.Equal("libs/conflict", parsed[3].Path);
        Assert.True(parsed[3].HasConflict);
        Assert.Equal("conflict", parsed[3].StatusLabel);
    }

    [Fact]
    public async Task GitWorktreeService_UpdateSubmodulesAsync_UpdatesOutOfSyncAndProtectsDirtySubmodules()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"agit-submod-update-{Guid.NewGuid():N}");
        var subOrigin = Path.Combine(tempRoot, "sub-origin");
        var mainOrigin = Path.Combine(tempRoot, "main-origin");
        var client = Path.Combine(tempRoot, "client");
        Directory.CreateDirectory(subOrigin);
        Directory.CreateDirectory(mainOrigin);

        var cli = new GitCliRunner();
        var service = new GitWorktreeService(cli);
        var previousAllowProtocol = Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL");

        try
        {
            // Git 2.38+ disables local file:// transport for submodule clones unless explicitly allowed.
            Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file");

            // 1. Create submodule repo with commit v1.
            Assert.True((await cli.RunAsync(subOrigin, ["init", "-b", "main"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(subOrigin, ["config", "user.email", "dev@test.local"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(subOrigin, ["config", "user.name", "Dev"], isReadOnly: false)).IsSuccess);
            await File.WriteAllTextAsync(Path.Combine(subOrigin, "lib.txt"), "v1\n");
            Assert.True((await cli.RunAsync(subOrigin, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(subOrigin, ["commit", "-m", "sub v1"], isReadOnly: false)).IsSuccess);

            // 2. Create superproject referencing submodule at v1.
            Assert.True((await cli.RunAsync(mainOrigin, ["init", "-b", "main"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(mainOrigin, ["config", "user.email", "dev@test.local"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(mainOrigin, ["config", "user.name", "Dev"], isReadOnly: false)).IsSuccess);
            var addSub = await cli.RunAsync(mainOrigin, ["-c", "protocol.file.allow=always", "submodule", "add", subOrigin, "libs/sub"], isReadOnly: false);
            Assert.True(addSub.IsSuccess, addSub.CombinedError);
            Assert.True((await cli.RunAsync(mainOrigin, ["commit", "-m", "add sub v1"], isReadOnly: false)).IsSuccess);

            // 3. Clone superproject WITHOUT initializing submodules first.
            var clone = await cli.RunAsync(tempRoot, ["-c", "protocol.file.allow=always", "clone", mainOrigin, client], isReadOnly: false);
            Assert.True(clone.IsSuccess, clone.CombinedError);
            Assert.True((await cli.RunAsync(client, ["config", "protocol.file.allow", "always"], isReadOnly: false)).IsSuccess);

            Assert.True(GitWorktreeService.HasSubmodules(client));
            var initialStatuses = await service.GetSubmoduleStatusAsync(client);
            Assert.Single(initialStatuses);
            Assert.True(initialStatuses[0].IsUninitialized);

            // 4. Init + update brings submodule to v1.
            var initRes = await service.UpdateSubmodulesAsync(client, init: true, recursive: true);
            Assert.True(initRes.IsSuccess, initRes.CombinedError);
            Assert.Equal("v1\n", (await File.ReadAllTextAsync(Path.Combine(client, "libs", "sub", "lib.txt"))).Replace("\r\n", "\n"));

            // 5. Advance submodule to v2 and record it in mainOrigin.
            await File.WriteAllTextAsync(Path.Combine(subOrigin, "lib.txt"), "v2\n");
            Assert.True((await cli.RunAsync(subOrigin, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(subOrigin, ["commit", "-m", "sub v2"], isReadOnly: false)).IsSuccess);

            var subInOrigin = Path.Combine(mainOrigin, "libs", "sub");
            Assert.True((await cli.RunAsync(subInOrigin, ["-c", "protocol.file.allow=always", "pull", "origin", "main"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(mainOrigin, ["add", "libs/sub"], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(mainOrigin, ["commit", "-m", "bump sub to v2"], isReadOnly: false)).IsSuccess);

            // 6. Pull superproject -> submodule is out of sync until UpdateSubmodulesAsync runs.
            var pullRes = await service.PullWorktreeAsync(client, rebase: false);
            Assert.True(pullRes.IsSuccess, pullRes.CombinedError);
            var afterPullStatuses = await service.GetSubmoduleStatusAsync(client);
            Assert.Single(afterPullStatuses);
            Assert.True(afterPullStatuses[0].IsOutOfSync);

            // 7. Dirty submodule is NOT overwritten by UpdateSubmodulesAsync (fails safely).
            var clientSubFile = Path.Combine(client, "libs", "sub", "lib.txt");
            await File.WriteAllTextAsync(clientSubFile, "local dirty edit\n");
            var dirtyUpdateRes = await service.UpdateSubmodulesAsync(client, init: false, recursive: true);
            Assert.False(dirtyUpdateRes.IsSuccess);
            Assert.Equal("local dirty edit\n", (await File.ReadAllTextAsync(clientSubFile)).Replace("\r\n", "\n"));

            // 8. Clean submodule -> UpdateSubmodulesAsync succeeds and checks out v2.
            Assert.True((await cli.RunAsync(Path.Combine(client, "libs", "sub"), ["checkout", "--", "lib.txt"], isReadOnly: false)).IsSuccess);
            var cleanUpdateRes = await service.UpdateSubmodulesAsync(client, init: false, recursive: true);
            Assert.True(cleanUpdateRes.IsSuccess, cleanUpdateRes.CombinedError);
            Assert.Equal("v2\n", (await File.ReadAllTextAsync(clientSubFile)).Replace("\r\n", "\n"));

            var finalStatuses = await service.GetSubmoduleStatusAsync(client);
            Assert.Single(finalStatuses);
            Assert.True(finalStatuses[0].IsUpToDate);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", previousAllowProtocol);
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
