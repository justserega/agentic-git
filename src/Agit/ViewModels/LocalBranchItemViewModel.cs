using Avalonia.Media;
using Avalonia.Media.Immutable;
using Agit.Models;

namespace Agit.ViewModels;

public sealed class LocalBranchItemViewModel
{
    private static readonly IBrush CheckedOutDot = new ImmutableSolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush LocalDot = new ImmutableSolidColorBrush(Color.Parse("#94A3B8"));
    private static readonly IBrush GoneDot = new ImmutableSolidColorBrush(Color.Parse("#D97706"));

    public LocalBranchInfo Model { get; }
    public string RepositoryRootPath { get; }
    public string? CheckedOutWorktreeAlias { get; }
    public string? CheckedOutWorktreePath { get; }

    public string Name => Model.Name;
    public string ShortSha => Model.ShortSha;
    public string LastCommitSubject => Model.LastCommitSubject;
    public string LastCommitAuthor => Model.LastCommitAuthor;
    public string? UpstreamBranch => Model.UpstreamBranch;
    public bool HasUpstream => !string.IsNullOrWhiteSpace(Model.UpstreamBranch);
    public bool IsUpstreamGone => Model.IsUpstreamGone;

    public bool IsCheckedOutInWorktree => !string.IsNullOrWhiteSpace(CheckedOutWorktreeAlias);
    public bool CanOpenAsWorktree => !IsCheckedOutInWorktree;
    public string WorktreeBadgeText => CheckedOutWorktreeAlias ?? string.Empty;

    public int AheadCount => Model.AheadCount;
    public int BehindCount => Model.BehindCount;
    public bool HasAhead => Model.AheadCount > 0;
    public bool HasIncoming => Model.BehindCount > 0;
    public bool HasAheadBehind => Model.AheadCount > 0 || Model.BehindCount > 0;

    public string AheadText => Model.AheadCount > 0 ? $"↑{Model.AheadCount}" : string.Empty;
    public string AheadBadgeText => Model.AheadCount > 0 ? $"↑{Model.AheadCount} OUTGOING" : string.Empty;
    public string IncomingText => Model.BehindCount > 0 ? $"↓{Model.BehindCount}" : string.Empty;
    public string IncomingBadgeText => Model.BehindCount > 0 ? $"↓{Model.BehindCount} INCOMING" : string.Empty;

    public bool CanPull => HasUpstream && !IsUpstreamGone;
    public string PullButtonLabel => HasIncoming ? $"Pull (↓{Model.BehindCount})" : "Pull";

    public bool CanPush => true;
    public string PushButtonLabel => HasAhead ? $"Push (↑{Model.AheadCount})" : "Push";

    public string AheadBehindText
    {
        get
        {
            if (Model.AheadCount > 0 && Model.BehindCount > 0)
            {
                return $"↑{Model.AheadCount} ↓{Model.BehindCount}";
            }

            if (Model.AheadCount > 0)
            {
                return $"↑{Model.AheadCount}";
            }

            if (Model.BehindCount > 0)
            {
                return $"↓{Model.BehindCount}";
            }

            return string.Empty;
        }
    }

    public IBrush DotBrush => IsCheckedOutInWorktree
        ? CheckedOutDot
        : IsUpstreamGone
            ? GoneDot
            : LocalDot;

    public string ActivityText => FormatRelativeTime(Model.LastCommitDate);

    public string CommitSummary => string.IsNullOrWhiteSpace(Model.LastCommitSubject)
        ? Model.ShortSha
        : $"{Model.ShortSha} · {Model.LastCommitSubject}";

    public LocalBranchItemViewModel(
        LocalBranchInfo model,
        string repositoryRootPath,
        string? checkedOutWorktreeAlias,
        string? checkedOutWorktreePath)
    {
        Model = model;
        RepositoryRootPath = repositoryRootPath;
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
