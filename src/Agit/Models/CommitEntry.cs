namespace Agit.Models;

public enum CommitDecorationKind
{
    HeadBranch,
    LocalBranch,
    RemoteBranch,
    Tag
}

public sealed record CommitDecoration(string Label, CommitDecorationKind Kind);

public sealed record CommitEntry(
    string FullSha,
    string ShortSha,
    string Subject,
    string Author,
    DateTimeOffset? Date,
    IReadOnlyList<CommitDecoration> Decorations,
    bool IsUncommitted = false,
    string? UncommittedSummary = null,
    bool IsIncoming = false,
    IReadOnlyList<string>? ParentShas = null,
    string Body = "")
{
    public IReadOnlyList<string> Parents => ParentShas ?? [];
    public bool IsMerge => Parents.Count > 1;
    public bool HasRemoteBranch => Decorations.Any(d => d.Kind == CommitDecorationKind.RemoteBranch);
}



