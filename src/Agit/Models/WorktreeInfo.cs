namespace Agit.Models;

public sealed record RawWorktreeEntry(
    string Path,
    string? HeadSha,
    string? BranchRef,
    bool IsBare,
    bool IsDetached,
    bool IsLocked,
    string? LockReason,
    bool IsPrunable,
    string? PruneReason,
    bool IsMain);

public sealed record ParsedWorktreeStatus(
    string? BranchName,
    string? UpstreamBranch,
    int AheadCount,
    int BehindCount,
    IReadOnlyList<ChangedFile> ChangedFiles)
{
    public int StagedCount => ChangedFiles.Count(f =>
        f.Kind is ChangedFileKind.Staged or ChangedFileKind.StagedAndModified or ChangedFileKind.Added or ChangedFileKind.Renamed
        || (f.IndexStatus != '.' && f.IndexStatus != '?' && f.Kind != ChangedFileKind.Conflicted));

    public int ModifiedCount => ChangedFiles.Count(f =>
        f.Kind is ChangedFileKind.Modified or ChangedFileKind.StagedAndModified or ChangedFileKind.Deleted
        || (f.WorkTreeStatus != '.' && f.WorkTreeStatus != '?' && f.Kind != ChangedFileKind.Conflicted));

    public int UntrackedCount => ChangedFiles.Count(f => f.Kind == ChangedFileKind.Untracked);
    public int ConflictCount => ChangedFiles.Count(f => f.Kind == ChangedFileKind.Conflicted);
    public bool IsDirty => ChangedFiles.Count > 0;
}

public sealed record WorktreeInfo(
    string Path,
    string Name,
    string? HeadSha,
    string ShortSha,
    string BranchName,
    bool IsMain,
    bool IsBare,
    bool IsDetached,
    bool IsLocked,
    string? LockReason,
    bool IsPrunable,
    string? PruneReason,
    bool DirectoryExists,
    string? UpstreamBranch,
    int AheadCount,
    int BehindCount,
    string? LastCommitSubject,
    string? LastCommitAuthor,
    DateTimeOffset? LastCommitDate,
    DateTimeOffset? LastModifiedUtc,
    string? AgentHint,
    IReadOnlyList<ChangedFile> ChangedFiles,
    int StagedCount,
    int ModifiedCount,
    int UntrackedCount,
    int ConflictCount,
    string? StatusError)
{
    public bool IsDirty => ChangedFiles.Count > 0;
    public bool HasConflicts => ConflictCount > 0;
    public int TotalChanges => ChangedFiles.Count;
}
