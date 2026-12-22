using Avalonia.Media;
using Avalonia.Media.Immutable;
using Agit.Models;

namespace Agit.ViewModels;

public sealed class ChangedFileViewModel
{
    private static readonly IBrush AddedBg = new ImmutableSolidColorBrush(Color.Parse("#2216A34A"));
    private static readonly IBrush AddedFg = new ImmutableSolidColorBrush(Color.Parse("#15803D"));
    private static readonly IBrush ModifiedBg = new ImmutableSolidColorBrush(Color.Parse("#26D97706"));
    private static readonly IBrush ModifiedFg = new ImmutableSolidColorBrush(Color.Parse("#B45309"));
    private static readonly IBrush DeletedBg = new ImmutableSolidColorBrush(Color.Parse("#22DC2626"));
    private static readonly IBrush DeletedFg = new ImmutableSolidColorBrush(Color.Parse("#DC2626"));
    private static readonly IBrush StagedBg = new ImmutableSolidColorBrush(Color.Parse("#222563EB"));
    private static readonly IBrush StagedFg = new ImmutableSolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush UntrackedBg = new ImmutableSolidColorBrush(Color.Parse("#229333EA"));
    private static readonly IBrush UntrackedFg = new ImmutableSolidColorBrush(Color.Parse("#9333EA"));
    private static readonly IBrush ConflictBg = new ImmutableSolidColorBrush(Color.Parse("#28E11D48"));
    private static readonly IBrush ConflictFg = new ImmutableSolidColorBrush(Color.Parse("#E11D48"));

    public ChangedFile Model { get; }
    public UncommittedDiffScope DiffScope { get; }

    public string RelativePath => Model.RelativePath;
    public string DisplayPath => Model.DisplayPath;
    public ChangedFileKind Kind => EffectiveKind;
    public bool IsSubmoduleEntry => Model.IsSubmoduleEntry;
    public bool IsInsideSubmodule => Model.IsInsideSubmodule;
    public bool IsSubmoduleRelated => Model.IsSubmoduleEntry || Model.IsInsideSubmodule;

    public string SelectionKey => DiffScope switch
    {
        UncommittedDiffScope.Staged => $"staged:{RelativePath}",
        UncommittedDiffScope.Unstaged => $"unstaged:{RelativePath}",
        _ => RelativePath
    };

    public bool HasDiffScopeBadge => DiffScope != UncommittedDiffScope.Combined;
    public bool IsStagedScope => DiffScope == UncommittedDiffScope.Staged;
    public bool IsUnstagedScope => DiffScope == UncommittedDiffScope.Unstaged;

    public string DiffScopeLabel => DiffScope switch
    {
        UncommittedDiffScope.Staged => "STAGED",
        UncommittedDiffScope.Unstaged => "UNSTAGED",
        _ => string.Empty
    };

    public IBrush DiffScopeBackground => DiffScope == UncommittedDiffScope.Staged ? StagedBg : ModifiedBg;
    public IBrush DiffScopeForeground => DiffScope == UncommittedDiffScope.Staged ? StagedFg : ModifiedFg;

    public string SubmoduleToolTip => IsSubmoduleEntry
        ? $"Git submodule: {Model.RelativePath}"
        : IsInsideSubmodule
            ? $"Inside git submodule: {Model.SubmodulePath}"
            : string.Empty;

    private ChangedFileKind EffectiveKind => DiffScope switch
    {
        UncommittedDiffScope.Staged => Model.IndexStatus switch
        {
            'A' => ChangedFileKind.Added,
            'D' => ChangedFileKind.Deleted,
            'R' => ChangedFileKind.Renamed,
            _ => ChangedFileKind.Modified
        },
        UncommittedDiffScope.Unstaged => Model.Kind == ChangedFileKind.Untracked
            ? ChangedFileKind.Untracked
            : Model.WorkTreeStatus switch
            {
                'D' => ChangedFileKind.Deleted,
                'A' => ChangedFileKind.Added,
                _ => ChangedFileKind.Modified
            },
        _ => Model.Kind
    };

    public string StatusCode => DiffScope == UncommittedDiffScope.Combined
        ? Model.StatusCode
        : EffectiveKind switch
        {
            ChangedFileKind.Untracked => "??",
            ChangedFileKind.Conflicted => "UU",
            ChangedFileKind.Renamed => "R",
            ChangedFileKind.Added => "A",
            ChangedFileKind.Deleted => "D",
            _ => "M"
        };

    public IBrush BadgeBackground => EffectiveKind switch
    {
        ChangedFileKind.Added => AddedBg,
        ChangedFileKind.Deleted => DeletedBg,
        ChangedFileKind.Staged => StagedBg,
        ChangedFileKind.Untracked => UntrackedBg,
        ChangedFileKind.Conflicted => ConflictBg,
        ChangedFileKind.Renamed => StagedBg,
        _ => ModifiedBg
    };

    public IBrush BadgeForeground => EffectiveKind switch
    {
        ChangedFileKind.Added => AddedFg,
        ChangedFileKind.Deleted => DeletedFg,
        ChangedFileKind.Staged => StagedFg,
        ChangedFileKind.Untracked => UntrackedFg,
        ChangedFileKind.Conflicted => ConflictFg,
        ChangedFileKind.Renamed => StagedFg,
        _ => ModifiedFg
    };

    public ChangedFileViewModel(ChangedFile model, UncommittedDiffScope diffScope = UncommittedDiffScope.Combined)
    {
        Model = model;
        DiffScope = diffScope;
    }
}
