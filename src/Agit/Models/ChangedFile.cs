namespace Agit.Models;

public enum UncommittedDiffScope
{
    Combined,
    Staged,
    Unstaged
}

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
    ChangedFileKind Kind,
    string? SubmodulePath = null,
    string? SubmoduleState = null)
{
    public bool IsSubmoduleEntry => !string.IsNullOrEmpty(SubmoduleState) && SubmoduleState.StartsWith('S');
    public bool HasSubmoduleCommitChange => IsSubmoduleEntry && SubmoduleState!.Length >= 2 && SubmoduleState[1] == 'C';
    public bool HasSubmoduleTrackedChanges => IsSubmoduleEntry && SubmoduleState!.Length >= 3 && SubmoduleState[2] == 'M';
    public bool HasSubmoduleUntrackedChanges => IsSubmoduleEntry && SubmoduleState!.Length >= 4 && SubmoduleState[3] == 'U';
    public bool HasSubmoduleDirtyWorkTree => HasSubmoduleTrackedChanges || HasSubmoduleUntrackedChanges;
    public bool IsInsideSubmodule => !string.IsNullOrEmpty(SubmodulePath);

    public string SubmoduleRelativePath => GetPathInsideSubmodule(RelativePath);

    public string GetPathInsideSubmodule(string path)
    {
        if (string.IsNullOrEmpty(SubmodulePath))
        {
            return path;
        }

        var normalizedSubmodule = SubmodulePath.Replace('\\', '/').TrimEnd('/');
        var normalizedPath = path.Replace('\\', '/');
        var prefix = normalizedSubmodule + "/";
        return normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? normalizedPath[prefix.Length..]
            : normalizedPath;
    }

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
