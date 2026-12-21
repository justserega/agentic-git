using Agit.Models;
using Agit.Services;
using Xunit;

namespace Agit.Tests;

public sealed class CommitSearchTests
{
    [Fact]
    public void Parse_HandlesFreeTermsQuotesFiltersAndConventionalCommitPrefixes()
    {
        var parsed = CommitSearchHelper.Parse("feat: \"dark mode\" author:\"Jane Doe\" file:.\\src\\Views\\MainWindow.axaml sha:eb4cfc2");

        Assert.False(parsed.IsEmpty);
        Assert.Equal(["feat:", "dark mode"], parsed.FreeTerms);
        Assert.Equal(["Jane Doe"], parsed.AuthorTerms);
        Assert.Equal(["src/Views/MainWindow.axaml"], parsed.FileTerms);
        Assert.Equal(["eb4cfc2"], parsed.ShaTerms);
    }

    [Fact]
    public void Parse_IgnoresIncompletePrefixWhileUserIsTyping()
    {
        var parsed = CommitSearchHelper.Parse("author:");
        Assert.True(parsed.IsEmpty);

        var parsedWithFree = CommitSearchHelper.Parse("modal file:");
        Assert.False(parsedWithFree.IsEmpty);
        Assert.Equal(["modal"], parsedWithFree.FreeTerms);
        Assert.Empty(parsedWithFree.FileTerms);
    }

    [Theory]
    [InlineData("MainWindow", ":(icase)*MainWindow*")]
    [InlineData(@"src\Agit\Views\MainWindow.axaml", ":(icase)*src/Agit/Views/MainWindow.axaml*")]
    [InlineData("*.axaml", ":(icase)*.axaml")]
    public void BuildGitPathspec_FormatsCaseInsensitivePathspecs(string input, string expected)
    {
        Assert.Equal(expected, CommitSearchHelper.BuildGitPathspec(input));
    }

    [Fact]
    public void MatchesEntry_MatchesAcrossSubjectBodyAuthorShaAndDecorations()
    {
        var entry = new CommitEntry(
            FullSha: "eb4cfc27a652e7a00ea6ff8f32851f4b05b691fa",
            ShortSha: "eb4cfc2",
            Subject: "Align project tabs and Info modal",
            Author: "Alice Developer",
            Date: DateTimeOffset.UtcNow,
            Decorations:
            [
                new CommitDecoration("main", CommitDecorationKind.HeadBranch),
                new CommitDecoration("v1.2.0", CommitDecorationKind.Tag)
            ],
            Body: "Includes keyboard accessibility improvements.");

        Assert.True(CommitSearchHelper.MatchesEntry(entry, CommitSearchHelper.Parse("modal")));
        Assert.True(CommitSearchHelper.MatchesEntry(entry, CommitSearchHelper.Parse("accessibility")));
        Assert.True(CommitSearchHelper.MatchesEntry(entry, CommitSearchHelper.Parse("alice modal")));
        Assert.True(CommitSearchHelper.MatchesEntry(entry, CommitSearchHelper.Parse("eb4cfc2")));
        Assert.True(CommitSearchHelper.MatchesEntry(entry, CommitSearchHelper.Parse("v1.2.0")));
        Assert.True(CommitSearchHelper.MatchesEntry(entry, CommitSearchHelper.Parse("author:alice tabs")));
        Assert.False(CommitSearchHelper.MatchesEntry(entry, CommitSearchHelper.Parse("author:modal")));
        Assert.False(CommitSearchHelper.MatchesEntry(entry, CommitSearchHelper.Parse("sha:deadbeef")));
    }

    [Fact]
    public void BuildFlat_CreatesSingleLaneRowsWithoutEdges()
    {
        var entries = new List<CommitEntry>
        {
            new("a1", "a1", "Merge PR", "Alice", null, [], ParentShas: ["p1", "p2"]),
            new("b2", "b2", "Older commit", "Bob", null, [], ParentShas: ["p0"])
        };

        var rows = CommitGraphBuilder.BuildFlat(entries);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(0, r.CommitLane);
            Assert.Equal(1, r.MaxLaneCount);
            Assert.Empty(r.TopEdges);
            Assert.Empty(r.BottomEdges);
        });
        Assert.True(rows[0].IsMerge);
        Assert.False(rows[1].IsMerge);
    }

    [Fact]
    public async Task GitWorktreeService_SearchCommitsAsync_FindsByMessageAuthorShaFileAndRespectsBranchScope()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"agit-search-test-{Guid.NewGuid():N}");
        var repo = Path.Combine(tempRoot, "repo");
        Directory.CreateDirectory(repo);

        var cli = new GitCliRunner();
        var service = new GitWorktreeService(cli);

        async Task<string> CommitAsAsync(string authorName, string authorEmail, string fileName, string content, string message)
        {
            var fullPath = Path.Combine(repo, fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllTextAsync(fullPath, content);
            Assert.True((await cli.RunAsync(repo, ["add", "."], isReadOnly: false)).IsSuccess);
            Assert.True((await cli.RunAsync(
                repo,
                ["-c", $"user.name={authorName}", "-c", $"user.email={authorEmail}", "commit", "-m", message],
                isReadOnly: false)).IsSuccess);

            var shaRes = await cli.RunAsync(repo, ["rev-parse", "HEAD"]);
            Assert.True(shaRes.IsSuccess);
            return shaRes.StandardOutput.Trim();
        }

        try
        {
            Assert.True((await cli.RunAsync(repo, ["init", "-b", "main"], isReadOnly: false)).IsSuccess);

            var c1Sha = await CommitAsAsync("Alice Smith", "alice@test.local", "README.md", "# App\n", "Initial project setup");
            var c2Sha = await CommitAsAsync("Bob Jones", "bob@test.local", "src/Auth.cs", "class Auth {}\n", "feat: add OAuth login flow");
            var c3Sha = await CommitAsAsync("Alice Smith", "alice@test.local", "src/Payments.cs", "class Pay {}\n", "Fix payment retry timeout\n\nHandles transient gateway errors.");
            var c4Sha = await CommitAsAsync("Bob Jones", "bob@test.local", "README.md", "# App\nDocs\n", "Обновить документацию по поиску");

            // Create a separate branch with a branch-only commit
            Assert.True((await cli.RunAsync(repo, ["checkout", "-b", "feature/search"], isReadOnly: false)).IsSuccess);
            var featureSha = await CommitAsAsync("Charlie Dev", "charlie@test.local", "src/Search.cs", "class Search {}\n", "Add branch-only search widget");

            // Switch back to main
            Assert.True((await cli.RunAsync(repo, ["checkout", "main"], isReadOnly: false)).IsSuccess);

            // 1. Plain message substring (case-insensitive)
            var oauthResults = await service.SearchCommitsAsync(repo, "oauth", revision: "main");
            Assert.Single(oauthResults, c => c.FullSha == c2Sha);

            // 2. Commit body match
            var bodyResults = await service.SearchCommitsAsync(repo, "gateway", revision: "main");
            Assert.Single(bodyResults, c => c.FullSha == c3Sha);

            // 3. Cyrillic / Unicode message search
            var cyrillicResults = await service.SearchCommitsAsync(repo, "документацию", revision: "main");
            Assert.Single(cyrillicResults, c => c.FullSha == c4Sha);

            // 4. Author + message multi-word search
            var combinedResults = await service.SearchCommitsAsync(repo, "alice payment", revision: "main");
            Assert.Single(combinedResults, c => c.FullSha == c3Sha);

            // 5. Explicit author: filter
            var bobResults = await service.SearchCommitsAsync(repo, "author:bob", revision: "main");
            Assert.Equal(2, bobResults.Count);
            Assert.All(bobResults, c => Assert.Contains("Bob", c.Author));

            // 6. Explicit file: filter
            var authFileResults = await service.SearchCommitsAsync(repo, "file:Auth.cs", revision: "main");
            Assert.Single(authFileResults, c => c.FullSha == c2Sha);

            // 7. Combined author: + file: filter
            var bobReadmeResults = await service.SearchCommitsAsync(repo, "author:bob file:README.md", revision: "main");
            Assert.Single(bobReadmeResults, c => c.FullSha == c4Sha);

            // 8. SHA prefix search respects branch ancestry
            var mainShaSearch = await service.SearchCommitsAsync(repo, c1Sha[..7], revision: "main");
            Assert.Single(mainShaSearch, c => c.FullSha == c1Sha);

            var leakedFeatureSha = await service.SearchCommitsAsync(repo, featureSha[..7], revision: "main");
            Assert.Empty(leakedFeatureSha);

            var featureBranchSha = await service.SearchCommitsAsync(repo, featureSha[..7], revision: "feature/search");
            Assert.Single(featureBranchSha, c => c.FullSha == featureSha);

            // 9. Upcoming range search (main..feature/search) finds only incoming commits by message, author, file, and SHA
            var upcomingMsg = await service.SearchIncomingCommitsAsync(repo, "main", "feature/search", "widget");
            var upcomingMatch = Assert.Single(upcomingMsg);
            Assert.Equal(featureSha, upcomingMatch.FullSha);
            Assert.True(upcomingMatch.IsIncoming);

            var upcomingFile = await service.SearchIncomingCommitsAsync(repo, "main", "feature/search", "file:Search.cs");
            Assert.Single(upcomingFile, c => c.FullSha == featureSha && c.IsIncoming);

            var upcomingAuthor = await service.SearchIncomingCommitsAsync(repo, "main", "feature/search", "author:charlie");
            Assert.Single(upcomingAuthor, c => c.FullSha == featureSha && c.IsIncoming);

            var upcomingSha = await service.SearchIncomingCommitsAsync(repo, "main", "feature/search", featureSha[..7]);
            Assert.Single(upcomingSha, c => c.FullSha == featureSha && c.IsIncoming);

            // Local main commits must NOT appear in upcoming range search
            var mainCommitInUpcomingByMsg = await service.SearchIncomingCommitsAsync(repo, "main", "feature/search", "oauth");
            Assert.Empty(mainCommitInUpcomingByMsg);

            var mainCommitInUpcomingBySha = await service.SearchIncomingCommitsAsync(repo, "main", "feature/search", c2Sha[..7]);
            Assert.Empty(mainCommitInUpcomingBySha);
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
