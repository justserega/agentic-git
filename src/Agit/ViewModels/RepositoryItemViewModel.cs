using Agit.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Agit.ViewModels;

public sealed partial class RepositoryItemViewModel : ViewModelBase
{
    public RepositoryEntry Entry { get; }

    public string RootPath => Entry.RootPath;
    public string DisplayName => Entry.DisplayName;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    [NotifyPropertyChangedFor(nameof(HasWorktreeCount))]
    private int _worktreeCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    [NotifyPropertyChangedFor(nameof(HasDirtyWorktrees))]
    private int _dirtyWorktreeCount;

    public bool HasWorktreeCount => WorktreeCount > 0;
    public bool HasDirtyWorktrees => DirtyWorktreeCount > 0;

    public string SummaryText => WorktreeCount == 0
        ? ""
        : DirtyWorktreeCount > 0
            ? $"{WorktreeCount} · {DirtyWorktreeCount}*"
            : $"{WorktreeCount}";

    public RepositoryItemViewModel(RepositoryEntry entry)
    {
        Entry = entry;
    }
}
