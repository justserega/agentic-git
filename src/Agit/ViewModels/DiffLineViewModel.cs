using Agit.Models;

namespace Agit.ViewModels;

public sealed class DiffLineViewModel
{
    public DiffLine Model { get; }

    public string Text => Model.Text;
    public string OldLineNumber => Model.OldLineNumber ?? string.Empty;
    public string NewLineNumber => Model.NewLineNumber ?? string.Empty;
    public DiffLineKind Kind => Model.Kind;

    public bool IsAdded => Kind == DiffLineKind.Added;
    public bool IsRemoved => Kind == DiffLineKind.Removed;
    public bool IsHunk => Kind == DiffLineKind.HunkHeader;
    public bool IsHeader => Kind == DiffLineKind.FileHeader;
    public bool IsInfo => Kind == DiffLineKind.Info;

    public DiffLineViewModel(DiffLine model)
    {
        Model = model;
    }
}
