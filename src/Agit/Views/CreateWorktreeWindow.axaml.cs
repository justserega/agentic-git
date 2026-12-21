using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Agit.ViewModels;

namespace Agit.Views;

public sealed partial class CreateWorktreeWindow : Window
{
    public CreateWorktreeWindow()
    {
        InitializeComponent();

        if (OperatingSystem.IsMacOS())
        {
            WindowDecorations = WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 40;
            TitleBarHost.Height = 40;
            CloseCaptionButton.IsVisible = false;
            TitleBarHost.Padding = new Thickness(84, 0, 14, 0);
        }

        Opened += OnWindowOpened;
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (DataContext is CreateWorktreeViewModel vm)
        {
            vm.CloseRequested = createdPath => Close(createdPath);
        }

        BranchNameTextBox.Focus();
        BranchNameTextBox.SelectAll();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is CreateWorktreeViewModel vm && !vm.IsSubmitting)
        {
            vm.SubmitCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnTargetPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is CreateWorktreeViewModel vm)
        {
            if (e.Key == Key.Enter && !vm.IsSubmitting)
            {
                vm.SubmitCommand.Execute(null);
                e.Handled = true;
                return;
            }

            vm.MarkTargetPathManuallyEdited();
        }
    }

    private async void OnBrowseTargetFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CreateWorktreeViewModel vm)
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Parent Folder for New Worktree",
            AllowMultiple = false
        });

        var picked = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            vm.SetTargetFolderFromPicker(picked);
        }
    }
}
