namespace Agit.Models;

public enum DiffLineKind
{
    Context,
    Added,
    Removed,
    HunkHeader,
    FileHeader,
    Info
}

public sealed record DiffLine(
    DiffLineKind Kind,
    string Text,
    string? OldLineNumber = null,
    string? NewLineNumber = null);
