namespace Agit.Models;

public sealed record LocalBranchInfo(
    string Name,
    string ShortSha,
    string LastCommitSubject,
    string LastCommitAuthor,
    DateTimeOffset? LastCommitDate,
    string? UpstreamBranch,
    int AheadCount,
    int BehindCount,
    bool IsUpstreamGone);
