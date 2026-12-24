using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Agit.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly Action<bool> _onAutoRefreshChanged;
    private readonly Action<bool> _onIsDarkThemeChanged;
    private readonly Action<bool> _onPullUseRebaseChanged;
    private readonly Action<bool> _onPullUpdateSubmodulesChanged;

    public string AppVersionText { get; }

    [ObservableProperty]
    private bool _autoRefreshEnabled;

    [ObservableProperty]
    private bool _isDarkTheme;

    [ObservableProperty]
    private bool _pullUseRebase;

    [ObservableProperty]
    private bool _pullUpdateSubmodules;

    public Action? CloseRequested { get; set; }

    public SettingsViewModel(
        string currentVersion,
        bool autoRefreshEnabled,
        bool isDarkTheme,
        bool pullUseRebase,
        bool pullUpdateSubmodules,
        Action<bool> onAutoRefreshChanged,
        Action<bool> onIsDarkThemeChanged,
        Action<bool> onPullUseRebaseChanged,
        Action<bool> onPullUpdateSubmodulesChanged)
    {
        AppVersionText = $"Agit v{currentVersion}";
        _autoRefreshEnabled = autoRefreshEnabled;
        _isDarkTheme = isDarkTheme;
        _pullUseRebase = pullUseRebase;
        _pullUpdateSubmodules = pullUpdateSubmodules;
        _onAutoRefreshChanged = onAutoRefreshChanged;
        _onIsDarkThemeChanged = onIsDarkThemeChanged;
        _onPullUseRebaseChanged = onPullUseRebaseChanged;
        _onPullUpdateSubmodulesChanged = onPullUpdateSubmodulesChanged;
    }

    partial void OnAutoRefreshEnabledChanged(bool value) => _onAutoRefreshChanged(value);
    partial void OnIsDarkThemeChanged(bool value) => _onIsDarkThemeChanged(value);
    partial void OnPullUseRebaseChanged(bool value) => _onPullUseRebaseChanged(value);
    partial void OnPullUpdateSubmodulesChanged(bool value) => _onPullUpdateSubmodulesChanged(value);

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke();
    }
}
