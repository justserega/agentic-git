using Avalonia.Controls;
using Avalonia.Input;
using Agit.ViewModels;

namespace Agit.Views;

public sealed partial class ConfirmActionWindow : Window
{
    public ConfirmActionWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (DataContext is ConfirmActionViewModel vm)
        {
            vm.CloseRequested = confirmed => Close(confirmed);
        }
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
        {
            BeginMoveDrag(e);
        }
    }
}
