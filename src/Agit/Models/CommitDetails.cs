namespace Agit.Models;

public sealed record CommitDetails(
    string FullSha,
    string ShortSha,
    string TreeSha,
    IReadOnlyList<string> ParentShas,
    string AuthorName,
    string AuthorEmail,
    DateTimeOffset? AuthorDate,
    string CommitterName,
    string CommitterEmail,
    DateTimeOffset? CommitterDate,
    string SignatureStatus,
    string? Signer,
    string? SigningKey,
    IReadOnlyList<CommitDecoration> Decorations,
    string Subject,
    string Body,
    string? CherryPickedFromSha,
    IReadOnlyList<string> Trailers,
    string? DiffStatSummary,
    IReadOnlyList<string> ContainedInBranches,
    int TotalContainedBranches)
{
    public bool IsMerge => ParentShas.Count > 1;
    public bool IsCherryPick => !string.IsNullOrWhiteSpace(CherryPickedFromSha);
    public bool CommitterDiffersFromAuthor =>
        !string.Equals(AuthorName, CommitterName, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(AuthorEmail, CommitterEmail, StringComparison.OrdinalIgnoreCase);

    public bool DatesDifferSignificantly =>
        AuthorDate.HasValue && CommitterDate.HasValue
        && Math.Abs((CommitterDate.Value - AuthorDate.Value).TotalMinutes) >= 1.0;

    public bool HasSignature => !string.IsNullOrWhiteSpace(SignatureStatus) && SignatureStatus != "N";
}
