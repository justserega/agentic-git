using Avalonia.Media;
using Avalonia.Media.Immutable;
using Agit.Models;

namespace Agit.ViewModels;

public sealed class WorktreeItemViewModel
{
    private static readonly IBrush CleanBg = new ImmutableSolidColorBrush(Color.Parse("#2016A34A"));
    private static readonly IBrush CleanFg = new ImmutableSolidColorBrush(Color.Parse("#15803D"));
    private static readonly IBrush DirtyBg = new ImmutableSolidColorBrush(Color.Parse("#26D97706"));
    private static readonly IBrush DirtyFg = new ImmutableSolidColorBrush(Color.Parse("#B45309"));
    private static readonly IBrush ConflictBg = new ImmutableSolidColorBrush(Color.Parse("#26E11D48"));
    private static readonly IBrush ConflictFg = new ImmutableSolidColorBrush(Color.Parse("#E11D48"));
    private static readonly IBrush MissingBg = new ImmutableSolidColorBrush(Color.Parse("#24DB2777"));
    private static readonly IBrush MissingFg = new ImmutableSolidColorBrush(Color.Parse("#BE185D"));
    private static readonly IBrush NeutralBg = new ImmutableSolidColorBrush(Color.Parse("#1F64748B"));
    private static readonly IBrush NeutralFg = new ImmutableSolidColorBrush(Color.Parse("#475569"));

    private static readonly IBrush DotClean = new ImmutableSolidColorBrush(Color.Parse("#16A34A"));
    private static readonly IBrush DotDirty = new ImmutableSolidColorBrush(Color.Parse("#D97706"));
    private static readonly IBrush DotConflict = new ImmutableSolidColorBrush(Color.Parse("#E11D48"));
    private static readonly IBrush DotNeutral = new ImmutableSolidColorBrush(Color.Parse("#94A3B8"));

    public WorktreeInfo Model { get; }
    public string RepositoryRootPath { get; }
    public string RepositoryName { get; }

    public string Name => Model.Name;
    public string Path => Model.Path;
    public string BranchName => Model.BranchName;
    public string ShortSha => Model.ShortSha;
    public bool IsMain => Model.IsMain;
    public bool IsLinked => !Model.IsMain && !Model.IsBare;
    public bool IsBare => Model.IsBare;
    public bool IsDetached => Model.IsDetached;
    public bool IsLocked => Model.IsLocked;
    public string? LockReason => Model.LockReason;
    public bool IsPrunable => Model.IsPrunable || !Model.DirectoryExists;
    public bool DirectoryExists => Model.DirectoryExists;
    public bool IsDirty => Model.IsDirty;
    public bool HasConflicts => Model.HasConflicts;
    public int TotalChanges => Model.TotalChanges;
    public bool CanRemove => !Model.IsMain;

    /// <summary>
    /// Short worktree prefix for the sidebar: "main" for the primary worktree, folder name (e.g. "wt1") for linked ones.
    /// </summary>
    public string WorktreeAlias => Model.IsMain ? "main" : Model.Name;

    /// <summary>
    /// Sidebar title in the format "main - branch" or "wt1 - branch1".
    /// </summary>
    public string SidebarLabel => $"{WorktreeAlias} - {BranchName}";

    public string? AgentHint => Model.AgentHint;
    public bool HasAgentHint => !string.IsNullOrWhiteSpace(Model.AgentHint);

    public string? UpstreamBranch => Model.UpstreamBranch;
    public bool HasUpstream => !string.IsNullOrWhiteSpace(Model.UpstreamBranch);

    public int AheadCount => Model.AheadCount;
    public int BehindCount => Model.BehindCount;
    public bool HasAhead => Model.AheadCount > 0;
    public bool HasIncoming => Model.BehindCount > 0;
    public bool HasAheadBehind => Model.AheadCount > 0 || Model.BehindCount > 0;

    public string AheadText => Model.AheadCount > 0 ? $"↑{Model.AheadCount}" : string.Empty;
    public string AheadBadgeText => Model.AheadCount > 0 ? $"↑{Model.AheadCount} OUTGOING" : string.Empty;
    public string IncomingText => Model.BehindCount > 0 ? $"↓{Model.BehindCount}" : string.Empty;
    public string IncomingBadgeText => Model.BehindCount > 0 ? $"↓{Model.BehindCount} INCOMING" : string.Empty;

    public bool CanPull => !Model.IsBare && !Model.IsDetached && Model.DirectoryExists && HasUpstream;
    public string PullButtonLabel => HasIncoming ? $"Pull (↓{Model.BehindCount})" : "Pull";

    public bool CanPush => !Model.IsBare && !Model.IsDetached && Model.DirectoryExists;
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

    public string CompactCountText
    {
        get
        {
            if (Model.IsBare) return "bare";
            if (!Model.DirectoryExists || Model.IsPrunable) return "!";
            if (Model.HasConflicts) return $"!{Model.ConflictCount}";
            if (Model.IsDirty) return Model.TotalChanges.ToString();
            return string.Empty;
        }
    }

    public bool HasCompactBadge => !string.IsNullOrEmpty(CompactCountText);

    public IBrush StatusDotBrush
    {
        get
        {
            if (Model.IsBare) return DotNeutral;
            if (!Model.DirectoryExists || Model.IsPrunable || Model.HasConflicts) return DotConflict;
            if (Model.IsDirty) return DotDirty;
            return DotClean;
        }
    }

    public string StatusBadgeText
    {
        get
        {
            if (Model.IsBare) return "BARE";
            if (!Model.DirectoryExists || Model.IsPrunable) return "PRUNABLE";
            if (Model.HasConflicts) return $"CONFLICT ({Model.ConflictCount})";
            if (Model.IsDirty) return $"{Model.TotalChanges} CHANGED";
            return "CLEAN";
        }
    }

    public IBrush StatusBackgroundBrush
    {
        get
        {
            if (Model.IsBare) return NeutralBg;
            if (!Model.DirectoryExists || Model.IsPrunable) return MissingBg;
            if (Model.HasConflicts) return ConflictBg;
            if (Model.IsDirty) return DirtyBg;
            return CleanBg;
        }
    }

    public IBrush StatusForegroundBrush
    {
        get
        {
            if (Model.IsBare) return NeutralFg;
            if (!Model.DirectoryExists || Model.IsPrunable) return MissingFg;
            if (Model.HasConflicts) return ConflictFg;
            if (Model.IsDirty) return DirtyFg;
            return CleanFg;
        }
    }

    public string CommitSummary
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Model.StatusError))
            {
                return Model.StatusError;
            }

            if (string.IsNullOrWhiteSpace(Model.LastCommitSubject))
            {
                return Model.ShortSha;
            }

            return $"{Model.ShortSha} · {Model.LastCommitSubject}";
        }
    }

    public string ChangesBreakdown
    {
        get
        {
            if (!Model.DirectoryExists) return "Folder missing on disk";
            if (Model.IsBare) return "Bare repository";
            if (!Model.IsDirty) return "Working tree clean";

            var parts = new List<string>(4);
            if (Model.ConflictCount > 0) parts.Add($"!{Model.ConflictCount} conflict");
            if (Model.StagedCount > 0) parts.Add($"+{Model.StagedCount} staged");
            if (Model.ModifiedCount > 0) parts.Add($"~{Model.ModifiedCount} mod");
            if (Model.UntrackedCount > 0) parts.Add($"?{Model.UntrackedCount} untracked");
            return string.Join(" · ", parts);
        }
    }

    public string ActivityText => FormatRelativeTime(Model.LastModifiedUtc ?? Model.LastCommitDate);

    public string LockActionLabel => Model.IsLocked ? "Unlock" : "Lock";

    public IReadOnlyList<ChangedFileViewModel> ChangedFiles { get; }

    public WorktreeItemViewModel(WorktreeInfo model, string repositoryRootPath, string repositoryName)
    {
        Model = model;
        RepositoryRootPath = repositoryRootPath;
        RepositoryName = repositoryName;
        ChangedFiles = model.ChangedFiles.Select(f => new ChangedFileViewModel(f)).ToList();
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
