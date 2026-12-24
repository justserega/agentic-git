namespace Agit.Models;

public sealed record SubmoduleStatusEntry(
    string Path,
    string Sha,
    char StatusChar,
    string? Describe)
{
    public bool IsUninitialized => StatusChar == '-';
    public bool IsOutOfSync => StatusChar == '+';
    public bool HasConflict => StatusChar == 'U';
    public bool IsUpToDate => StatusChar == ' ';

    public string ShortSha => Sha.Length >= 7 ? Sha[..7] : Sha;

    public string StatusLabel => StatusChar switch
    {
        '-' => "uninitialized",
        '+' => "out of sync",
        'U' => "conflict",
        _ => "up to date"
    };
}
