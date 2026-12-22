namespace Agit.Models;

public sealed record RemoteBranchInfo(
    string FullName,
    string RemoteName,
    string ShortBranchName,
    string ShortSha,
    string LastCommitSubject,
    string LastCommitAuthor,
    DateTimeOffset? LastCommitDate);
