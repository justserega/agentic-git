using Agit.Models;
using Agit.ViewModels;
using Xunit;

namespace Agit.Tests;

public sealed class LocalBranchTreeTests
{
    private static LocalBranchItemViewModel MakeBranch(string name, string subject = "commit") =>
        new(
            new LocalBranchInfo(
                Name: name,
                ShortSha: "abc1234",
                LastCommitSubject: subject,
                LastCommitAuthor: "Dev",
                LastCommitDate: DateTimeOffset.UtcNow,
                UpstreamBranch: null,
                AheadCount: 0,
                BehindCount: 0,
                IsUpstreamGone: false),
            repositoryRootPath: "/repo",
            checkedOutWorktreeAlias: null,
            checkedOutWorktreePath: null);

    [Fact]
    public void BuildTree_GroupsBySlashPrioritizesRootBranchesAndCompactsSingleChildChains()
    {
        var branches = new[]
        {
            MakeBranch("fix/login"),
            MakeBranch("scratch"),
            MakeBranch("feature/ui/dark-mode"),
            MakeBranch("feature/auth"),
            MakeBranch("team/backend/api"),
            MakeBranch("team/backend/jobs"),
            MakeBranch("develop"),
            MakeBranch("main")
        };

        var tree = LocalBranchTreeNodeViewModel.BuildTree(branches);

        // Root order: main, develop, scratch, then folders alphabetically (feature, fix, team/backend)
        Assert.Equal(6, tree.Count);

        Assert.False(tree[0].IsFolder);
        Assert.Equal("main", tree[0].Name);

        Assert.False(tree[1].IsFolder);
        Assert.Equal("develop", tree[1].Name);

        Assert.False(tree[2].IsFolder);
        Assert.Equal("scratch", tree[2].Name);

        var featureFolder = tree[3];
        Assert.True(featureFolder.IsFolder);
        Assert.Equal("feature", featureFolder.Name);
        Assert.Equal("feature", featureFolder.FullPath);
        Assert.Equal(2, featureFolder.BranchCount);
        Assert.Equal(2, featureFolder.Children.Count);
        Assert.Equal("auth", featureFolder.Children[0].Name);
        Assert.False(featureFolder.Children[0].IsFolder);
        Assert.True(featureFolder.Children[1].IsFolder);
        Assert.Equal("ui", featureFolder.Children[1].Name);
        Assert.Equal("feature/ui", featureFolder.Children[1].FullPath);
        Assert.Equal("dark-mode", Assert.Single(featureFolder.Children[1].Children).Name);

        var fixFolder = tree[4];
        Assert.True(fixFolder.IsFolder);
        Assert.Equal("fix", fixFolder.Name);
        Assert.Equal(1, fixFolder.BranchCount);
        Assert.Equal("login", Assert.Single(fixFolder.Children).Name);

        // Compacted single-child folder chain: team -> backend becomes "team/backend"
        var teamFolder = tree[5];
        Assert.True(teamFolder.IsFolder);
        Assert.Equal("team/backend", teamFolder.Name);
        Assert.Equal("team/backend", teamFolder.FullPath);
        Assert.Equal(2, teamFolder.BranchCount);
        Assert.Equal(["api", "jobs"], teamFolder.Children.Select(c => c.Name).ToArray());
    }

    [Fact]
    public void BuildTree_PreservesCollapsedFoldersAndExpandsAllWhenSearching()
    {
        var branches = new[]
        {
            MakeBranch("main"),
            MakeBranch("feature/a"),
            MakeBranch("feature/b"),
            MakeBranch("fix/c")
        };

        var initialTree = LocalBranchTreeNodeViewModel.BuildTree(branches);
        var featureNode = Assert.Single(initialTree, n => n.IsFolder && n.FullPath == "feature");
        Assert.True(featureNode.IsExpanded);

        featureNode.IsExpanded = false;
        var collapsed = new HashSet<string>(StringComparer.Ordinal);
        LocalBranchTreeNodeViewModel.CollectCollapsedFolders(initialTree, collapsed);
        Assert.Contains("feature", collapsed);

        var rebuilt = LocalBranchTreeNodeViewModel.BuildTree(branches, collapsedFolderPaths: collapsed, expandAll: false);
        Assert.False(Assert.Single(rebuilt, n => n.IsFolder && n.FullPath == "feature").IsExpanded);
        Assert.True(Assert.Single(rebuilt, n => n.IsFolder && n.FullPath == "fix").IsExpanded);

        var searchTree = LocalBranchTreeNodeViewModel.BuildTree(branches, collapsedFolderPaths: collapsed, expandAll: true);
        Assert.True(Assert.Single(searchTree, n => n.IsFolder && n.FullPath == "feature").IsExpanded);
    }

    [Fact]
    public void FindBranchNode_LocatesNestedBranchByFullName()
    {
        var branches = new[]
        {
            MakeBranch("main"),
            MakeBranch("feature/ui/tree-view")
        };

        var tree = LocalBranchTreeNodeViewModel.BuildTree(branches);
        var found = LocalBranchTreeNodeViewModel.FindBranchNode(tree, "feature/ui/tree-view");

        Assert.NotNull(found);
        Assert.False(found!.IsFolder);
        Assert.Equal("tree-view", found.Name);
        Assert.Equal("feature/ui/tree-view", found.Branch?.Name);
    }

    [Fact]
    public void CommitItemViewModel_HidesUnrelatedRemoteBranchesAndKeepsLocalAndRelatedOnes()
    {
        var entry = new CommitEntry(
            FullSha: "1111111111111111111111111111111111111111",
            ShortSha: "1111111",
            Subject: "Some commit",
            Author: "Dev",
            Date: DateTimeOffset.UtcNow,
            Decorations:
            [
                new CommitDecoration("js/fix-1", CommitDecorationKind.HeadBranch),
                new CommitDecoration("origin/js/fix-1", CommitDecorationKind.RemoteBranch),
                new CommitDecoration("develop", CommitDecorationKind.LocalBranch),
                new CommitDecoration("origin/develop", CommitDecorationKind.RemoteBranch),
                new CommitDecoration("origin/custom-upstream", CommitDecorationKind.RemoteBranch),
                new CommitDecoration("origin/teammate/unrelated", CommitDecorationKind.RemoteBranch),
                new CommitDecoration("origin/release/old", CommitDecorationKind.RemoteBranch),
                new CommitDecoration("v1.0.0", CommitDecorationKind.Tag)
            ]);

        var localBranches = new HashSet<string>(StringComparer.Ordinal) { "develop", "js/fix-1" };
        var trackedUpstreams = new HashSet<string>(StringComparer.Ordinal) { "origin/custom-upstream" };

        var vm = new CommitItemViewModel(
            entry,
            activeBranchName: "js/fix-1",
            activeUpstreamBranch: "origin/js/fix-1",
            localBranchNames: localBranches,
            trackedUpstreamBranches: trackedUpstreams);

        var labels = vm.Decorations.Select(d => d.Model.Label).ToArray();
        Assert.Contains("js/fix-1", labels);
        Assert.Contains("origin/js/fix-1", labels);
        Assert.Contains("develop", labels);
        Assert.Contains("origin/develop", labels);
        Assert.Contains("origin/custom-upstream", labels);
        Assert.Contains("v1.0.0", labels);
        Assert.DoesNotContain("origin/teammate/unrelated", labels);
        Assert.DoesNotContain("origin/release/old", labels);
    }
}
