using Agit.Models;
using Agit.Services;
using Agit.ViewModels;
using Xunit;

namespace Agit.Tests;

public sealed class RemoteBranchTreeTests
{
    private static RemoteBranchItemViewModel MakeRemote(string fullName, string subject = "commit")
    {
        var slash = fullName.IndexOf('/');
        return new RemoteBranchItemViewModel(
            new RemoteBranchInfo(
                FullName: fullName,
                RemoteName: fullName[..slash],
                ShortBranchName: fullName[(slash + 1)..],
                ShortSha: "abc1234",
                LastCommitSubject: subject,
                LastCommitAuthor: "Dev",
                LastCommitDate: DateTimeOffset.UtcNow),
            repositoryRootPath: "/repo",
            localBranchName: null,
            checkedOutWorktreeAlias: null,
            checkedOutWorktreePath: null);
    }

    [Fact]
    public void ParseRemoteBranches_ParsesRefsAndSkipsSymbolicHead()
    {
        var raw = string.Join('\u001e',
            "origin/HEAD\u001f1111111\u001fHead ref\u001fAlice\u001f2026-01-01T10:00:00Z",
            "origin/main\u001f2222222\u001fMain commit\u001fAlice\u001f2026-01-02T10:00:00Z",
            "origin/feature/auth/login\u001f3333333\u001fLogin flow\u001fBob\u001f2026-01-03T10:00:00Z",
            "upstream/develop\u001f4444444\u001fDev commit\u001fCarol\u001f2026-01-04T10:00:00Z");

        var parsed = GitWorktreeParser.ParseRemoteBranches(raw);

        Assert.Equal(3, parsed.Count);

        Assert.Equal("origin/main", parsed[0].FullName);
        Assert.Equal("origin", parsed[0].RemoteName);
        Assert.Equal("main", parsed[0].ShortBranchName);
        Assert.Equal("2222222", parsed[0].ShortSha);

        Assert.Equal("origin/feature/auth/login", parsed[1].FullName);
        Assert.Equal("origin", parsed[1].RemoteName);
        Assert.Equal("feature/auth/login", parsed[1].ShortBranchName);
        Assert.Equal("Login flow", parsed[1].LastCommitSubject);

        Assert.Equal("upstream/develop", parsed[2].FullName);
        Assert.Equal("upstream", parsed[2].RemoteName);
        Assert.Equal("develop", parsed[2].ShortBranchName);
    }

    [Fact]
    public void BuildTree_GroupsByRemoteRootPrioritizesOriginAndCompactsNestedFolders()
    {
        var branches = new[]
        {
            MakeRemote("upstream/release/v1"),
            MakeRemote("origin/team/backend/api"),
            MakeRemote("origin/team/backend/jobs"),
            MakeRemote("origin/develop"),
            MakeRemote("origin/main")
        };

        var tree = RemoteBranchTreeNodeViewModel.BuildTree(branches);

        Assert.Equal(2, tree.Count);

        var origin = tree[0];
        Assert.True(origin.IsFolder);
        Assert.True(origin.IsRemoteRoot);
        Assert.Equal("origin", origin.Name);
        Assert.Equal(4, origin.BranchCount);
        Assert.Equal(3, origin.Children.Count);

        Assert.False(origin.Children[0].IsFolder);
        Assert.Equal("main", origin.Children[0].Name);

        Assert.False(origin.Children[1].IsFolder);
        Assert.Equal("develop", origin.Children[1].Name);

        var teamFolder = origin.Children[2];
        Assert.True(teamFolder.IsFolder);
        Assert.False(teamFolder.IsRemoteRoot);
        Assert.Equal("team/backend", teamFolder.Name);
        Assert.Equal("origin/team/backend", teamFolder.FullPath);
        Assert.Equal(["api", "jobs"], teamFolder.Children.Select(c => c.Name).ToArray());

        // Remote root "upstream" stays intact even when it has only a single nested folder
        var upstream = tree[1];
        Assert.True(upstream.IsRemoteRoot);
        Assert.Equal("upstream", upstream.Name);
        var releaseFolder = Assert.Single(upstream.Children);
        Assert.Equal("release", releaseFolder.Name);
        Assert.Equal("v1", Assert.Single(releaseFolder.Children).Name);
    }

    [Fact]
    public void BuildTree_PreservesCollapsedFoldersAndFindsNestedRemoteBranch()
    {
        var branches = new[]
        {
            MakeRemote("origin/main"),
            MakeRemote("origin/feature/a"),
            MakeRemote("origin/feature/b")
        };

        var tree = RemoteBranchTreeNodeViewModel.BuildTree(branches);
        var origin = Assert.Single(tree);
        var feature = Assert.Single(origin.Children, n => n.IsFolder && n.FullPath == "origin/feature");
        Assert.True(feature.IsExpanded);

        feature.IsExpanded = false;
        var collapsed = new HashSet<string>(StringComparer.Ordinal);
        RemoteBranchTreeNodeViewModel.CollectCollapsedFolders(tree, collapsed);
        Assert.Contains("origin/feature", collapsed);

        var rebuilt = RemoteBranchTreeNodeViewModel.BuildTree(branches, collapsedFolderPaths: collapsed, expandAll: false);
        var rebuiltFeature = Assert.Single(rebuilt[0].Children, n => n.IsFolder && n.FullPath == "origin/feature");
        Assert.False(rebuiltFeature.IsExpanded);

        var searchTree = RemoteBranchTreeNodeViewModel.BuildTree(branches, collapsedFolderPaths: collapsed, expandAll: true);
        Assert.True(Assert.Single(searchTree[0].Children, n => n.IsFolder && n.FullPath == "origin/feature").IsExpanded);

        var found = RemoteBranchTreeNodeViewModel.FindBranchNode(tree, "origin/feature/b");
        Assert.NotNull(found);
        Assert.Equal("b", found!.Name);
        Assert.Equal("origin/feature/b", found.Branch?.FullName);
    }
}
