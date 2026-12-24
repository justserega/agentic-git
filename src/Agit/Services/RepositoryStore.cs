using System.Text.Json;
using Agit.Models;

namespace Agit.Services;

public sealed record PersistedAppState(
    List<RepositoryEntry> Repositories,
    string? LastSelectedRepositoryPath,
    bool AutoRefreshEnabled,
    bool IsDarkTheme,
    int SchemaVersion = 2,
    bool PullUseRebase = false,
    bool PullUpdateSubmodules = false);

public sealed class RepositoryStore
{
    private const int CurrentSchemaVersion = 2;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _stateFilePath;
    private readonly string? _legacyStateFilePath;

    public RepositoryStore(string? customStateFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customStateFilePath))
        {
            _stateFilePath = customStateFilePath;
            return;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _stateFilePath = Path.Combine(localAppData, "Agit", "state.json");
        _legacyStateFilePath = Path.Combine(localAppData, "AvaGit", "state.json");
    }

    public PersistedAppState Load()
    {
        try
        {
            var pathToRead = File.Exists(_stateFilePath)
                ? _stateFilePath
                : (!string.IsNullOrWhiteSpace(_legacyStateFilePath) && File.Exists(_legacyStateFilePath)
                    ? _legacyStateFilePath
                    : null);

            if (pathToRead is not null)
            {
                var json = File.ReadAllText(pathToRead);
                var parsed = JsonSerializer.Deserialize<PersistedAppState>(json, JsonOptions);
                if (parsed is not null)
                {
                    if (parsed.SchemaVersion < CurrentSchemaVersion)
                    {
                        return parsed with { IsDarkTheme = false, SchemaVersion = CurrentSchemaVersion };
                    }

                    return parsed;
                }
            }
        }
        catch
        {
            // Fall back to default state if corrupted or unreadable.
        }

        return new PersistedAppState([], null, AutoRefreshEnabled: true, IsDarkTheme: false, SchemaVersion: CurrentSchemaVersion);
    }

    public void Save(PersistedAppState state)
    {
        var toSave = state with { SchemaVersion = CurrentSchemaVersion };
        _ = Task.Run(() =>
        {
            try
            {
                var dir = Path.GetDirectoryName(_stateFilePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var json = JsonSerializer.Serialize(toSave, JsonOptions);
                File.WriteAllText(_stateFilePath, json);
            }
            catch
            {
                // Ignore persistence errors (e.g. read-only profile).
            }
        });
    }
}
