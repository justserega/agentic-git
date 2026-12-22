using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace Agit.Services;

public sealed class AppUpdateService
{
    public const string DefaultRepositoryUrl = "https://github.com/justserega/agentic-git";

    private readonly UpdateManager? _manager;

    public bool IsInstalled => _manager?.IsInstalled ?? false;

    public string CurrentVersion
    {
        get
        {
            if (_manager?.CurrentVersion is { } v)
            {
                return v.ToString();
            }

            var infoVersion = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVersion))
            {
                var plusIndex = infoVersion.IndexOf('+');
                return plusIndex > 0 ? infoVersion[..plusIndex] : infoVersion;
            }

            return Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";
        }
    }

    public AppUpdateService(string? repositoryUrl = null)
    {
        try
        {
            var customUrl = Environment.GetEnvironmentVariable("AGIT_UPDATE_URL");
            if (!string.IsNullOrWhiteSpace(customUrl))
            {
                _manager = new UpdateManager(customUrl.Trim());
            }
            else
            {
                var source = new GithubSource(
                    repositoryUrl ?? DefaultRepositoryUrl,
                    accessToken: null,
                    prerelease: false);
                _manager = new UpdateManager(source);
            }
        }
        catch
        {
            // Running outside a Velopack-installed environment or offline initialization.
            _manager = null;
        }
    }

    public async Task<UpdateInfo?> CheckForUpdatesAsync()
    {
        if (_manager is null || !_manager.IsInstalled)
        {
            return null;
        }

        return await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
    }

    public async Task DownloadUpdatesAsync(
        UpdateInfo update,
        Action<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_manager is null || !_manager.IsInstalled)
        {
            return;
        }

        await _manager.DownloadUpdatesAsync(update, progress, cancellationToken).ConfigureAwait(false);
    }

    public void ApplyUpdatesAndRestart(UpdateInfo update)
    {
        if (_manager is null || !_manager.IsInstalled)
        {
            return;
        }

        Program.ShutdownSingleInstanceHandles();
        _manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
    }
}
