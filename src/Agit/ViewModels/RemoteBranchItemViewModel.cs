using Avalonia.Media;
using Avalonia.Media.Immutable;
using Agit.Models;

namespace Agit.ViewModels;

public sealed class RemoteBranchItemViewModel
{
    private static readonly IBrush RemoteDot = new ImmutableSolidColorBrush(Color.Parse("#0D9488"));
    private static readonly IBrush CheckedOutDot = new ImmutableSolidColorBrush(Color.Parse("#2563EB"));

    public RemoteBranchInfo Model { get; }
    public string RepositoryRootPath { get; }
    public string? LocalBranchName { get; }
    public string? CheckedOutWorktreeAlias { get; }
    public string? CheckedOutWorktreePath { get; }

    public string FullName => Model.FullName;
    public string RemoteName => Model.RemoteName;
    public string ShortBranchName => Model.ShortBranchName;
    public string ShortSha => Model.ShortSha;
    public string LastCommitSubject => Model.LastCommitSubject;
    public string LastCommitAuthor => Model.LastCommitAuthor;

    public bool HasLocalBranch => !string.IsNullOrWhiteSpace(LocalBranchName);
    public bool CanCreateLocalBranch => !HasLocalBranch;
    public bool IsCheckedOutInWorktree => !string.IsNullOrWhiteSpace(CheckedOutWorktreeAlias);
    public bool CanOpenAsWorktree => !IsCheckedOutInWorktree;
    public bool ShowLocalBadge => HasLocalBranch && !IsCheckedOutInWorktree;
    public string WorktreeBadgeText => CheckedOutWorktreeAlias ?? string.Empty;

    public IBrush DotBrush => IsCheckedOutInWorktree ? CheckedOutDot : RemoteDot;

    public string ActivityText => FormatRelativeTime(Model.LastCommitDate);

    public string CommitSummary => string.IsNullOrWhiteSpace(Model.LastCommitSubject)
        ? Model.ShortSha
        : $"{Model.ShortSha} · {Model.LastCommitSubject}";

    public RemoteBranchItemViewModel(
        RemoteBranchInfo model,
        string repositoryRootPath,
        string? localBranchName,
        string? checkedOutWorktreeAlias,
        string? checkedOutWorktreePath)
    {
        Model = model;
        RepositoryRootPath = repositoryRootPath;
        LocalBranchName = localBranchName;
        CheckedOutWorktreeAlias = checkedOutWorktreeAlias;
        CheckedOutWorktreePath = checkedOutWorktreePath;
    }

    private static string FormatRelativeTime(DateTimeOffset? timestamp)
    {
        if (timestamp is null)
        {
            return "—";
        }

        var delta = DateTimeOffset.UtcNow - timestamp.Value.ToUniversalTime();
        if (delta.TotalSeconds < 45) return "just now";
        if (delta.TotalMinutes < 60) return $"{Math.Max(1, (int)delta.TotalMinutes)}m ago";
        if (delta.TotalHours < 24) return $"{(int)delta.TotalHours}h ago";
        if (delta.TotalDays < 30) return $"{(int)delta.TotalDays}d ago";
        return timestamp.Value.LocalDateTime.ToString("yyyy-MM-dd");
    }
}
