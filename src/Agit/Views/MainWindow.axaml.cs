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
    private MainWindowViewModel? _subscribedViewModel;
    private bool _upcomingSectionVisible;
    private bool _hasCustomUpcomingSplit;
    private GridLength _savedUpcomingRowHeight = new(0.45, GridUnitType.Star);
    private GridLength _savedCommitsRowHeight = new(0.55, GridUnitType.Star);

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
        Closed += OnWindowClosed;
        PropertyChanged += OnWindowPropertyChanged;
        KeyDown += OnWindowKeyDown;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is MainWindowViewModel vm
            && e.PropertyName is nameof(MainWindowViewModel.HasIncomingCommits)
                or nameof(MainWindowViewModel.IncomingCommits))
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                UpdateUpcomingCommitsRowLayout(vm);
            }
            else
            {
                Dispatcher.UIThread.Post(() => UpdateUpcomingCommitsRowLayout(vm));
            }
        }
    }

    private void OnUpcomingSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        if (!_upcomingSectionVisible)
        {
            return;
        }

        var upcomingRow = CommitsTablesGrid.RowDefinitions[0];
        var commitsRow = CommitsTablesGrid.RowDefinitions[2];
        _hasCustomUpcomingSplit = true;
        _savedUpcomingRowHeight = upcomingRow.Height;
        _savedCommitsRowHeight = commitsRow.Height;
    }

    private void UpdateUpcomingCommitsRowLayout(MainWindowViewModel vm)
    {
        var upcomingRow = CommitsTablesGrid.RowDefinitions[0];
        var commitsRow = CommitsTablesGrid.RowDefinitions[2];

        if (!vm.HasIncomingCommits)
        {
            if (_upcomingSectionVisible && _hasCustomUpcomingSplit)
            {
                _savedUpcomingRowHeight = upcomingRow.Height;
                _savedCommitsRowHeight = commitsRow.Height;
            }

            _upcomingSectionVisible = false;
            upcomingRow.MinHeight = 0;
            upcomingRow.Height = new GridLength(0, GridUnitType.Pixel);
            commitsRow.Height = new GridLength(1, GridUnitType.Star);
            return;
        }

        upcomingRow.MinHeight = 54;

        if (!_upcomingSectionVisible)
        {
            _upcomingSectionVisible = true;
            if (_hasCustomUpcomingSplit)
            {
                upcomingRow.Height = _savedUpcomingRowHeight;
                commitsRow.Height = _savedCommitsRowHeight;
            }
            else
            {
                ApplyDefaultUpcomingSplit(vm.IncomingCommits.Count, upcomingRow, commitsRow);
            }
        }
        else if (!_hasCustomUpcomingSplit)
        {
            ApplyDefaultUpcomingSplit(vm.IncomingCommits.Count, upcomingRow, commitsRow);
        }
    }

    private void ApplyDefaultUpcomingSplit(int incomingCount, RowDefinition upcomingRow, RowDefinition commitsRow)
    {
        var totalHeight = CommitsTablesGrid.Bounds.Height > 110
            ? CommitsTablesGrid.Bounds.Height
            : 220;
        var visibleRows = Math.Clamp(incomingCount, 1, 3);
        var desiredHeight = 33 + visibleRows * 26 + 2;
        var ratio = Math.Clamp(desiredHeight / totalHeight, 0.25, 0.55);

        upcomingRow.Height = new GridLength(ratio, GridUnitType.Star);
        commitsRow.Height = new GridLength(1.0 - ratio, GridUnitType.Star);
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

        _subscribedViewModel = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        UpdateUpcomingCommitsRowLayout(vm);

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

    private void OnRemoteBranchTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        var treeViewItem = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (treeViewItem?.DataContext is RemoteBranchTreeNodeViewModel { IsFolder: true } folder)
        {
            folder.IsExpanded = !folder.IsExpanded;
            e.Handled = true;
        }
    }

    private void OnRemoteBranchContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var treeViewItem = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (treeViewItem?.DataContext is not RemoteBranchTreeNodeViewModel { Branch: { } remoteBranch } ||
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

        var localName = remoteBranch.LocalBranchName ?? remoteBranch.ShortBranchName;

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
                                    wt.BranchName.Equals(localName, StringComparison.Ordinal);
                var isCheckedOutElsewhere = remoteBranch.IsCheckedOutInWorktree &&
                                            !isAlreadyHere &&
                                            !string.IsNullOrWhiteSpace(remoteBranch.CheckedOutWorktreePath) &&
                                            Directory.Exists(remoteBranch.CheckedOutWorktreePath);

                var suffix = isAlreadyHere ? "✓ current" : null;
                var item = new MenuItem
                {
                    Header = BuildWorktreeMenuHeader(wt, suffix),
                    IsEnabled = !isAlreadyHere && !isCheckedOutElsewhere
                };

                if (isCheckedOutElsewhere)
                {
                    ToolTip.SetTip(item, $"Branch \"{localName}\" is already checked out in \"{remoteBranch.CheckedOutWorktreeAlias}\"");
                }

                var targetWt = wt;
                item.Click += (_, _) => _ = vm.CheckoutRemoteBranchInWorktreeAsync(remoteBranch, targetWt);
                checkoutMenu.Items.Add(item);
            }
        }

        checkoutMenu.Items.Add(new Separator());

        var newWorktreeItem = new MenuItem
        {
            Header = "+ New Worktree...",
            FontWeight = FontWeight.SemiBold,
            IsEnabled = remoteBranch.CanOpenAsWorktree
        };

        if (!remoteBranch.CanOpenAsWorktree)
        {
            ToolTip.SetTip(newWorktreeItem, $"Branch \"{localName}\" is already checked out in \"{remoteBranch.CheckedOutWorktreeAlias}\"");
        }
        else
        {
            newWorktreeItem.Foreground = GetThemeBrush("AccentPillFgBrush", Brushes.DodgerBlue);
            newWorktreeItem.Click += (_, _) => vm.OpenRemoteBranchAsWorktreeCommand.Execute(remoteBranch);
        }

        checkoutMenu.Items.Add(newWorktreeItem);
        menu.Items.Add(checkoutMenu);

        // 2. Create Local Branch (without creating a worktree)
        var createLocalItem = new MenuItem();
        if (remoteBranch.HasLocalBranch)
        {
            createLocalItem.Header = "Create Local Branch (exists)";
            createLocalItem.IsEnabled = false;
            ToolTip.SetTip(createLocalItem, $"Local branch \"{remoteBranch.LocalBranchName}\" already exists");
        }
        else
        {
            createLocalItem.Header = "Create Local Branch";
            ToolTip.SetTip(createLocalItem, $"Create local tracking branch \"{remoteBranch.ShortBranchName}\" without opening a worktree (git branch --track)");
            createLocalItem.Click += (_, _) => vm.CreateLocalBranchFromRemoteCommand.Execute(remoteBranch);
        }

        menu.Items.Add(createLocalItem);

        // 3. Merge > [worktrees]
        var mergeMenu = new MenuItem { Header = "Merge" };
        if (worktrees.Count == 0)
        {
            mergeMenu.Items.Add(new MenuItem { Header = "(no worktrees)", IsEnabled = false });
        }
        else
        {
            foreach (var wt in worktrees)
            {
                var item = new MenuItem
                {
                    Header = BuildWorktreeMenuHeader(wt, null)
                };

                var targetWt = wt;
                item.Click += (_, _) => _ = vm.MergeRemoteBranchIntoWorktreeAsync(remoteBranch, targetWt);
                mergeMenu.Items.Add(item);
            }
        }

        menu.Items.Add(mergeMenu);

        // 3. Copy Name + Delete Remote Branch
        menu.Items.Add(new Separator());

        var copyItem = new MenuItem { Header = "Copy Name" };
        copyItem.Click += (_, _) => vm.CopySelectedRemoteBranchNameCommand.Execute(remoteBranch);
        menu.Items.Add(copyItem);

        var deleteItem = new MenuItem
        {
            Header = "Delete Remote Branch",
            Foreground = new SolidColorBrush(Color.Parse("#DC2626"))
        };
        deleteItem.Click += (_, _) => vm.RequestDeleteRemoteBranchCommand.Execute(remoteBranch);
        menu.Items.Add(deleteItem);

        _localBranchContextMenu = menu;
        e.Handled = true;
        menu.Open(treeViewItem);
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
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };

        panel.Children.Add(new TextBlock
        {
            Text = wt.WorktreeAlias,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = primaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        panel.Children.Add(new TextBlock
        {
            Text = "—",
            FontSize = 12,
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        var branchText = new TextBlock
        {
            Text = wt.BranchName,
            FontSize = 12,
            Foreground = accentBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(branchText);

        if (wt.IsDirty)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"• {wt.TotalChanges}",
                FontSize = 10.5,
                Foreground = dirtyBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        if (!string.IsNullOrWhiteSpace(statusSuffix))
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"({statusSuffix})",
                FontSize = 10.5,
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
