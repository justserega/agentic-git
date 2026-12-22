using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Velopack;

namespace Agit;

internal sealed class Program
{
    private const string MutexName = @"Local\Agit_SingleInstance_Mutex_v1";
    private const string ActivateEventName = @"Local\Agit_ActivateWindow_Event_v1";

    private static Mutex? _instanceMutex;
    private static EventWaitHandle? _activateEvent;
    private static CancellationTokenSource? _listenerCts;

    [STAThread]
    public static void Main(string[] args)
    {
        // Must run before single-instance mutex so Velopack install/update/uninstall
        // hooks can complete cleanly without colliding with a running instance.
        VelopackApp.Build().Run();

        _instanceMutex = new Mutex(initiallyOwned: true, name: MutexName, createdNew: out var createdNew);
        if (!createdNew)
        {
            SignalExistingInstance();
            _instanceMutex.Dispose();
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            _activateEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, ActivateEventName);
            _listenerCts = new CancellationTokenSource();
            StartActivationListener(_activateEvent, _listenerCts.Token);
        }

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            ShutdownSingleInstanceHandles();
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();

    internal static void ShutdownSingleInstanceHandles()
    {
        var listenerCts = Interlocked.Exchange(ref _listenerCts, null);
        var activateEvent = Interlocked.Exchange(ref _activateEvent, null);
        var instanceMutex = Interlocked.Exchange(ref _instanceMutex, null);

        try
        {
            listenerCts?.Cancel();
            activateEvent?.Set();
        }
        catch
        {
            // Ignore shutdown races.
        }

        try
        {
            listenerCts?.Dispose();
        }
        catch
        {
        }

        try
        {
            activateEvent?.Dispose();
        }
        catch
        {
        }

        try
        {
            instanceMutex?.ReleaseMutex();
        }
        catch
        {
        }

        try
        {
            instanceMutex?.Dispose();
        }
        catch
        {
        }
    }

    private static void SignalExistingInstance()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using var existingEvent = EventWaitHandle.OpenExisting(ActivateEventName);
            existingEvent.Set();
        }
        catch
        {
            // Ignore if existing instance is still starting or shutting down.
        }
    }

    private static void StartActivationListener(EventWaitHandle activateEvent, CancellationToken ct)
    {
        var thread = new Thread(() =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (!activateEvent.WaitOne())
                    {
                        continue;
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (ct.IsCancellationRequested)
                {
                    break;
                }

                Dispatcher.UIThread.Post(BringMainWindowToFront);
            }
        })
        {
            IsBackground = true,
            Name = "Agit.SingleInstanceListener"
        };

        thread.Start();
    }

    private static void BringMainWindowToFront()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        var window = desktop.MainWindow;
        if (window is null)
        {
            return;
        }

        var wasMinimized = window.WindowState == WindowState.Minimized;
        if (wasMinimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Show();
        window.Topmost = true;
        window.Activate();
        window.Topmost = false;

        if (OperatingSystem.IsWindows())
        {
            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero)
            {
                if (wasMinimized)
                {
                    ShowWindow(handle, SwRestore);
                }

                SetForegroundWindow(handle);
            }
        }
    }

    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
