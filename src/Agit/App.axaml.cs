using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Agit.ViewModels;
using Agit.Views;

namespace Agit;

public sealed partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

            var viewModel = new MainWindowViewModel();
            var mainWindow = new MainWindow
            {
                DataContext = viewModel
            };

            mainWindow.Closed += (_, _) =>
            {
                viewModel.Dispose();
                Program.ShutdownSingleInstanceHandles();
            };

            desktop.MainWindow = mainWindow;
            desktop.ShutdownRequested += (_, _) =>
            {
                viewModel.Dispose();
                Program.ShutdownSingleInstanceHandles();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
