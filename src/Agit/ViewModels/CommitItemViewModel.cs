using Avalonia.Media;
using Avalonia.Media.Immutable;
using Agit.Models;
using Agit.Services;

namespace Agit.ViewModels;

public sealed class CommitDecorationViewModel
{
    public CommitDecoration Model { get; }
    public bool IsActiveBranch { get; }
    public bool IsActiveUpstream { get; }

    public string Label => Model.Kind switch
    {
        CommitDecorationKind.RemoteBranch => $"☁ {Model.Label}",
        CommitDecorationKind.Tag => $"# {Model.Label}",
        _ => Model.Label
    };

    public bool IsHead => IsActiveBranch;
    public bool IsRemote => Model.Kind == CommitDecorationKind.RemoteBranch;
    public bool IsTag => Model.Kind == CommitDecorationKind.Tag;
    public bool IsLocal => Model.Kind == CommitDecorationKind.LocalBranch;

    public CommitDecorationViewModel(CommitDecoration model, bool isActiveBranch = false, bool isActiveUpstream = false)
    {
        Model = model;
        IsActiveBranch = isActiveBranch;
        IsActiveUpstream = isActiveUpstream;
    }
}

public sealed class CommitItemViewModel
{
    public const string UncommittedKey = "__UNCOMMITTED__";

    private static readonly IBrush UncommittedDot = new ImmutableSolidColorBrush(Color.Parse("#D97706"));
    private static readonly IBrush IncomingDot = new ImmutableSolidColorBrush(Color.Parse("#0EA5E9"));
    private static readonly IBrush DecoratedDot = new ImmutableSolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush CommitDot = new ImmutableSolidColorBrush(Color.Parse("#94A3B8"));

    public CommitEntry Model { get; }
    public CommitGraphRow? GraphRow { get; }
    public bool IsBranchHead { get; }
    public bool IsRemoteTip { get; }
    public bool IsOutgoing { get; }

    public string Key => Model.IsUncommitted
        ? UncommittedKey
        : Model.IsIncoming
            ? $"incoming:{Model.FullSha}"
            : Model.FullSha;

    public bool IsUncommitted => Model.IsUncommitted;
    public bool IsIncoming => Model.IsIncoming;
    public bool IsMerge => Model.IsMerge;
    public string FullSha => Model.FullSha;
    public string ShortSha => Model.ShortSha;
    public string Subject => Model.Subject;
    public string Author => Model.Author;
    public IReadOnlyList<CommitDecorationViewModel> Decorations { get; }
    public bool HasDecorations => Decorations.Count > 0;
    public string DateText => Model.IsUncommitted ? "working tree" : FormatRelativeTime(Model.Date);

    public string ToolTipSummary => Model.IsUncommitted
        ? $"Not committed · {Author}"
        : $"{ShortSha} · {Subject}";

    public IBrush DotBrush => Model.IsUncommitted
        ? UncommittedDot
        : Model.IsIncoming
            ? IncomingDot
            : HasDecorations
                ? DecoratedDot
                : CommitDot;

    public FontWeight SubjectFontWeight => IsBranchHead
        ? FontWeight.Bold
        : Model.IsUncommitted || Model.IsIncoming || IsRemoteTip
            ? FontWeight.SemiBold
            : FontWeight.Normal;

    public FontWeight MetaFontWeight => IsBranchHead ? FontWeight.SemiBold : FontWeight.Normal;

    public CommitItemViewModel(
        CommitEntry model,
        CommitGraphRow? graphRow = null,
        bool isBranchHead = false,
        string? activeBranchName = null,
        string? activeUpstreamBranch = null,
        bool isOutgoing = false,
        IReadOnlySet<string>? localBranchNames = null,
        IReadOnlySet<string>? trackedUpstreamBranches = null)
    {
        Model = model;
        GraphRow = graphRow;
        IsBranchHead = isBranchHead;
        IsOutgoing = !model.IsUncommitted && !model.IsIncoming && isOutgoing;

        Decorations = model.Decorations
            .Where(d => ShouldDisplayDecoration(
                d,
                activeBranchName,
                activeUpstreamBranch,
                localBranchNames,
                trackedUpstreamBranches))
            .Select(d =>
            {
                var isActiveBranch = !string.IsNullOrWhiteSpace(activeBranchName)
                    ? (d.Kind is CommitDecorationKind.HeadBranch or CommitDecorationKind.LocalBranch)
                      && string.Equals(d.Label, activeBranchName, StringComparison.Ordinal)
                    : d.Kind == CommitDecorationKind.HeadBranch;

                var isActiveUpstream = d.Kind == CommitDecorationKind.RemoteBranch
                    && !string.IsNullOrWhiteSpace(activeUpstreamBranch)
                    && string.Equals(d.Label, activeUpstreamBranch, StringComparison.Ordinal);

                return new CommitDecorationViewModel(d, isActiveBranch, isActiveUpstream);
            })
            .ToList();

        IsRemoteTip = !model.IsUncommitted
            && !model.IsIncoming
            && Decorations.Any(d => d.IsActiveUpstream);
    }

    private static bool ShouldDisplayDecoration(
        CommitDecoration decoration,
        string? activeBranchName,
        string? activeUpstreamBranch,
        IReadOnlySet<string>? localBranchNames,
        IReadOnlySet<string>? trackedUpstreamBranches)
    {
        if (decoration.Kind != CommitDecorationKind.RemoteBranch)
        {
            return true;
        }

        if (localBranchNames is null && trackedUpstreamBranches is null)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(activeUpstreamBranch)
            && string.Equals(decoration.Label, activeUpstreamBranch, StringComparison.Ordinal))
        {
            return true;
        }

        if (trackedUpstreamBranches is not null && trackedUpstreamBranches.Contains(decoration.Label))
        {
            return true;
        }

        var slashIdx = decoration.Label.IndexOf('/');
        if (slashIdx > 0 && slashIdx < decoration.Label.Length - 1)
        {
            var shortName = decoration.Label[(slashIdx + 1)..];
            if (!string.IsNullOrWhiteSpace(activeBranchName)
                && string.Equals(shortName, activeBranchName, StringComparison.Ordinal))
            {
                return true;
            }

            if (localBranchNames is not null && localBranchNames.Contains(shortName))
            {
                return true;
            }
        }

        return false;
    }

    public static CommitEntry CreateUncommittedEntry(WorktreeItemViewModel worktree)
    {
        return new CommitEntry(
            FullSha: UncommittedKey,
            ShortSha: "WIP",
            Subject: "Not committed",
            Author: worktree.ChangesBreakdown,
            Date: worktree.Model.LastModifiedUtc,
            Decorations: [new CommitDecoration($"{worktree.TotalChanges} changed", CommitDecorationKind.Tag)],
            IsUncommitted: true,
            UncommittedSummary: worktree.ChangesBreakdown);
    }

    public static CommitItemViewModel CreateUncommitted(WorktreeItemViewModel worktree, CommitGraphRow? graphRow = null)
    {
        return new CommitItemViewModel(CreateUncommittedEntry(worktree), graphRow);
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
