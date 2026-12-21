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

    public string RelativePath => Model.RelativePath;
    public string DisplayPath => Model.DisplayPath;
    public string StatusCode => Model.StatusCode;
    public ChangedFileKind Kind => Model.Kind;

    public IBrush BadgeBackground => Kind switch
    {
        ChangedFileKind.Added => AddedBg,
        ChangedFileKind.Deleted => DeletedBg,
        ChangedFileKind.Staged => StagedBg,
        ChangedFileKind.Untracked => UntrackedBg,
        ChangedFileKind.Conflicted => ConflictBg,
        ChangedFileKind.Renamed => StagedBg,
        _ => ModifiedBg
    };

    public IBrush BadgeForeground => Kind switch
    {
        ChangedFileKind.Added => AddedFg,
        ChangedFileKind.Deleted => DeletedFg,
        ChangedFileKind.Staged => StagedFg,
        ChangedFileKind.Untracked => UntrackedFg,
        ChangedFileKind.Conflicted => ConflictFg,
        ChangedFileKind.Renamed => StagedFg,
        _ => ModifiedFg
    };

    public ChangedFileViewModel(ChangedFile model)
    {
        Model = model;
    }
}
