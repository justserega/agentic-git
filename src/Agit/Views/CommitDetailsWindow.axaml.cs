using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Agit.ViewModels;

namespace Agit.Views;

public sealed partial class CommitDetailsWindow : Window
{
    public CommitDetailsWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (DataContext is not CommitDetailsViewModel vm)
        {
            return;
        }

        vm.CloseRequested = Close;
        vm.CopyToClipboardAsync = async text =>
        {
            if (Clipboard is not null)
            {
                await Clipboard.SetTextAsync(text);
            }
        };

        await vm.LoadAsync();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnCopyParentShaClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: string sha } &&
            DataContext is CommitDetailsViewModel vm)
        {
            vm.CopyTextCommand.Execute(sha);
        }
    }
}
