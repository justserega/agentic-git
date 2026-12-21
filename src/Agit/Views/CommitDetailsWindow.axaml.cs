using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Agit.Services;
using Agit.ViewModels;

namespace Agit.Views;

public sealed partial class CommitDetailsWindow : Window
{
    public CommitDetailsWindow()
    {
        InitializeComponent();

        if (OperatingSystem.IsMacOS())
        {
            WindowDecorations = WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 44;
            TitleBarHost.Height = 44;
            CloseCaptionButton.IsVisible = false;
            TitleBarHost.Padding = new Thickness(88, 0, 14, 0);
        }

        Opened += OnWindowOpened;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (OperatingSystem.IsMacOS())
        {
            MacWindowChrome.ApplyUnifiedToolbar(this);
        }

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
