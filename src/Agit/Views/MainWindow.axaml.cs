using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Agit.Services;
using Agit.ViewModels;

namespace Agit.Views;

public sealed partial class MainWindow : Window
{
    private bool _initialized;
    private ContextMenu? _localBranchContextMenu;

    public MainWindow()
    {
        InitializeComponent();

        if (OperatingSystem.IsMacOS())
        {
            WindowDecorations = WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 46;
            TitleBarHost.Height = 46;
            WindowCaptionButtons.IsVisible = false;
            UpdateMacTitleBarPadding();
            CommitSearchTextBox.PlaceholderText = "Search commits (⌘F)...";
        }

        Opened += OnWindowOpened;
        PropertyChanged += OnWindowPropertyChanged;
        KeyDown += OnWindowKeyDown;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (OperatingSystem.IsMacOS()
            && e.Key == Key.F
            && e.KeyModifiers.HasFlag(KeyModifiers.Meta)
            && DataContext is MainWindowViewModel vm
            && vm.HasActiveInspector)
        {
            FocusCommitSearchBox();
            e.Handled = true;
        }
    }

    private void FocusCommitSearchBox()
    {
        CommitSearchTextBox.Focus();
        CommitSearchTextBox.SelectAll();
    }

    private void OnCommitSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (vm.IsCommitSearchActive)
            {
                vm.ClearCommitSearchCommand.Execute(null);
            }

            if (CommitsListBox.IsVisible)
            {
                CommitsListBox.Focus();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (vm.IsCommitSearchActive)
            {
                vm.ExecuteCommitSearchImmediately();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Down && (vm.HasCommits || vm.HasIncomingCommits))
        {
            if (vm.HasCommits)
            {
                if (vm.SelectedCommit is null)
                {
                    vm.SelectedCommit = vm.Commits[0];
                }

                CommitsListBox.Focus();
            }
            else if (vm.HasIncomingCommits)
            {
                if (vm.SelectedIncomingCommit is null)
                {
                    vm.SelectedIncomingCommit = vm.IncomingCommits[0];
                }

                UpcomingCommitsListBox.Focus();
            }

            e.Handled = true;
        }
    }

    private void OnCommitsListBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape
            && DataContext is MainWindowViewModel vm
            && vm.IsCommitSearchActive)
        {
            vm.ClearCommitSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void UpdateMacTitleBarPadding()
    {
        var leftPadding = WindowState == WindowState.FullScreen ? 12 : 88;
        TitleBarHost.Padding = new Thickness(leftPadding, 0, 12, 0);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == OffScreenMarginProperty || e.Property == WindowStateProperty)
        {
            var isMaximized = WindowState == WindowState.Maximized;
            RootGrid.Margin = isMaximized
                ? OffScreenMargin
                : new Thickness(0);

            MaximizeRestoreButton.Content = isMaximized ? "❐" : "☐";
            ToolTip.SetTip(MaximizeRestoreButton, isMaximized ? "Restore" : "Maximize");

            if (OperatingSystem.IsMacOS())
            {
                MacWindowChrome.ApplyUnifiedToolbar(this);
                UpdateMacTitleBarPadding();
            }
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (IsInteractiveTitleBarElement(e.Source as Visual))
        {
            return;
        }

        BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsInteractiveTitleBarElement(e.Source as Visual))
        {
            return;
        }

        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private static bool IsInteractiveTitleBarElement(Visual? source)
    {
        for (var current = source; current is not null; current = current.GetVisualParent())
        {
            if (current is Button or TextBox or ScrollBar)
            {
                return true;
            }

            if (current is Border border && border.Classes.Contains("project-tab"))
            {
                return true;
            }
        }

        return false;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (OperatingSystem.IsMacOS())
        {
            MacWindowChrome.ApplyUnifiedToolbar(this);
        }

        if (_initialized || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        _initialized = true;

        vm.PickFolderAsync = async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Git Repository or Workspace Folder",
                AllowMultiple = false
            });

            return folders.FirstOrDefault()?.TryGetLocalPath();
        };

        vm.CopyToClipboardAsync = async text =>
        {
            if (Clipboard is not null)
            {
                await Clipboard.SetTextAsync(text);
            }
        };

        vm.ShowCreateWorktreeDialogAsync = async createVm =>
        {
            var dialog = new CreateWorktreeWindow
            {
                DataContext = createVm
            };

            return await dialog.ShowDialog<string?>(this);
        };

        vm.ShowCommitDetailsDialogAsync = async detailsVm =>
        {
            var dialog = new CommitDetailsWindow
            {
                DataContext = detailsVm
            };

            await dialog.ShowDialog(this);
        };

        vm.ShowConfirmDialogAsync = async confirmVm =>
        {
            var dialog = new ConfirmActionWindow
            {
                DataContext = confirmVm
            };

            return await dialog.ShowDialog<bool>(this);
        };

        vm.RequestFocusCommitSearch = FocusCommitSearchBox;

        vm.RequestScrollSelectedCommitIntoView = () =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (vm.SelectedIncomingCommit is not null && UpcomingCommitsListBox.IsVisible)
                {
                    UpcomingCommitsListBox.ScrollIntoView(vm.SelectedIncomingCommit);
                }
                else if (vm.SelectedCommit is not null && CommitsListBox.IsVisible)
                {
                    CommitsListBox.ScrollIntoView(vm.SelectedCommit);
                }
            }, DispatcherPriority.Background);
        };

        await vm.InitializeAsync();
    }

    private void OnProjectTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            sender is Control { DataContext: RepositoryItemViewModel repo } &&
            DataContext is MainWindowViewModel vm)
        {
            vm.SelectRepositoryCommand.Execute(repo);
            e.Handled = true;
        }
    }

    private void OnOpenProjectInExplorerClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RepositoryItemViewModel repo } &&
            DataContext is MainWindowViewModel vm)
        {
            vm.OpenRepositoryInExplorerCommand.Execute(repo);
        }
    }

    private void OnCopyProjectPathClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RepositoryItemViewModel repo } &&
            DataContext is MainWindowViewModel vm)
        {
            vm.CopyRepositoryPathCommand.Execute(repo);
        }
    }

    private void OnCloseProjectTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RepositoryItemViewModel repo } &&
            DataContext is MainWindowViewModel vm)
        {
            vm.RemoveRepositoryCommand.Execute(repo);
        }
    }

    private void OnLocalBranchTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        var treeViewItem = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (treeViewItem?.DataContext is LocalBranchTreeNodeViewModel { IsFolder: true } folder)
        {
            folder.IsExpanded = !folder.IsExpanded;
            e.Handled = true;
        }
    }

    private void OnLocalBranchContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var treeViewItem = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (treeViewItem?.DataContext is not LocalBranchTreeNodeViewModel { Branch: { } branch } ||
            DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        _localBranchContextMenu?.Close();

        var menu = new ContextMenu
        {
            Placement = e.TryGetPosition(treeViewItem, out _)
                ? PlacementMode.Pointer
                : PlacementMode.BottomEdgeAlignedLeft
        };

        var worktrees = vm.AllWorktrees
            .Where(w => !w.IsBare && w.DirectoryExists)
            .ToList();

        // 1. Checkout > [worktrees] + New Worktree...
        var checkoutMenu = new MenuItem { Header = "Checkout" };
        if (worktrees.Count == 0)
        {
            checkoutMenu.Items.Add(new MenuItem { Header = "(no worktrees)", IsEnabled = false });
        }
        else
        {
            foreach (var wt in worktrees)
            {
                var isAlreadyHere = !wt.IsDetached &&
                                    wt.BranchName.Equals(branch.Name, StringComparison.Ordinal);
                var isCheckedOutElsewhere = branch.IsCheckedOutInWorktree &&
                                            !isAlreadyHere &&
                                            !string.IsNullOrWhiteSpace(branch.CheckedOutWorktreePath) &&
                                            Directory.Exists(branch.CheckedOutWorktreePath);

                var suffix = isAlreadyHere ? "✓ current" : null;
                var item = new MenuItem
                {
                    Header = BuildWorktreeMenuHeader(wt, suffix),
                    IsEnabled = !isAlreadyHere && !isCheckedOutElsewhere
                };

                if (isCheckedOutElsewhere)
                {
                    ToolTip.SetTip(item, $"Branch \"{branch.Name}\" is already checked out in \"{branch.CheckedOutWorktreeAlias}\"");
                }

                var targetWt = wt;
                item.Click += (_, _) => _ = vm.CheckoutBranchInWorktreeAsync(branch, targetWt);
                checkoutMenu.Items.Add(item);
            }
        }

        checkoutMenu.Items.Add(new Separator());

        var newWorktreeItem = new MenuItem
        {
            Header = "+ New Worktree...",
            FontWeight = FontWeight.SemiBold,
            IsEnabled = branch.CanOpenAsWorktree
        };

        if (!branch.CanOpenAsWorktree)
        {
            ToolTip.SetTip(newWorktreeItem, $"Branch \"{branch.Name}\" is already checked out in \"{branch.CheckedOutWorktreeAlias}\"");
        }
        else
        {
            newWorktreeItem.Foreground = GetThemeBrush("AccentPillFgBrush", Brushes.DodgerBlue);
            newWorktreeItem.Click += (_, _) => vm.OpenBranchAsWorktreeCommand.Execute(branch);
        }

        checkoutMenu.Items.Add(newWorktreeItem);

        menu.Items.Add(checkoutMenu);

        // 2. Merge > [worktrees]
        var mergeMenu = new MenuItem { Header = "Merge" };
        if (worktrees.Count == 0)
        {
            mergeMenu.Items.Add(new MenuItem { Header = "(no worktrees)", IsEnabled = false });
        }
        else
        {
            foreach (var wt in worktrees)
            {
                var isSameBranch = !wt.IsDetached &&
                                   wt.BranchName.Equals(branch.Name, StringComparison.Ordinal);

                var suffix = isSameBranch ? "same branch" : null;
                var item = new MenuItem
                {
                    Header = BuildWorktreeMenuHeader(wt, suffix),
                    IsEnabled = !isSameBranch
                };

                var targetWt = wt;
                item.Click += (_, _) => _ = vm.MergeBranchIntoWorktreeAsync(branch, targetWt);
                mergeMenu.Items.Add(item);
            }
        }

        menu.Items.Add(mergeMenu);

        // 3. Delete
        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem();
        if (branch.IsCheckedOutInWorktree)
        {
            deleteItem.Header = $"Delete (in {branch.CheckedOutWorktreeAlias})";
            deleteItem.IsEnabled = false;
            ToolTip.SetTip(deleteItem, $"Cannot delete branch while checked out in \"{branch.CheckedOutWorktreeAlias}\"");
        }
        else
        {
            deleteItem.Header = "Delete";
            deleteItem.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
            deleteItem.Click += (_, _) => vm.RequestDeleteLocalBranchCommand.Execute(branch);
        }

        menu.Items.Add(deleteItem);

        _localBranchContextMenu = menu;
        e.Handled = true;
        menu.Open(treeViewItem);
    }

    private StackPanel BuildWorktreeMenuHeader(WorktreeItemViewModel wt, string? statusSuffix)
    {
        var primaryBrush = GetThemeBrush("PrimaryTextBrush", Brushes.Black);
        var mutedBrush = GetThemeBrush("MutedTextBrush", Brushes.Gray);
        var accentBrush = GetThemeBrush("AccentPillFgBrush", Brushes.DodgerBlue);
        var dirtyBrush = GetThemeBrush("DirtyPillFgBrush", Brushes.DarkOrange);

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        panel.Children.Add(new TextBlock
        {
            Text = wt.WorktreeAlias,
            FontWeight = FontWeight.SemiBold,
            Foreground = primaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        panel.Children.Add(new TextBlock
        {
            Text = "—",
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        var branchText = new TextBlock
        {
            Text = wt.BranchName,
            Foreground = accentBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(branchText);

        if (wt.IsDirty)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"• {wt.TotalChanges}",
                FontSize = 11,
                Foreground = dirtyBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        if (!string.IsNullOrWhiteSpace(statusSuffix))
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"({statusSuffix})",
                FontSize = 11,
                Foreground = mutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        return panel;
    }

    private IBrush GetThemeBrush(string key, IBrush fallback)
    {
        return this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush
            ? brush
            : fallback;
    }
}
