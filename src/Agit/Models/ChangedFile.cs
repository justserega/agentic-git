namespace Agit.Models;

public enum ChangedFileKind
{
    Modified,
    Staged,
    StagedAndModified,
    Added,
    Deleted,
    Renamed,
    Untracked,
    Conflicted
}

public sealed record ChangedFile(
    string RelativePath,
    string? OriginalPath,
    char IndexStatus,
    char WorkTreeStatus,
    ChangedFileKind Kind)
{
    public string StatusCode => Kind switch
    {
        ChangedFileKind.Untracked => "??",
        ChangedFileKind.Conflicted => "UU",
        ChangedFileKind.Renamed => "R",
        ChangedFileKind.Added => "A",
        ChangedFileKind.Deleted => "D",
        ChangedFileKind.Staged => "S",
        ChangedFileKind.StagedAndModified => "SM",
        _ => "M"
    };

    public string DisplayPath => string.IsNullOrEmpty(OriginalPath)
        ? RelativePath
        : $"{OriginalPath} -> {RelativePath}";
}
