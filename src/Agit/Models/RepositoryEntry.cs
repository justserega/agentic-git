namespace Agit.Models;

public sealed record RepositoryEntry(
    string RootPath,
    string DisplayName,
    DateTimeOffset AddedAt);
