using System.Diagnostics;

namespace Agit.Services;

public sealed class ShellLauncher
{
    public void OpenInFileManager(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{directoryPath}\"",
                UseShellExecute = true
            });
        }
        else if (OperatingSystem.IsMacOS())
        {
            Process.Start("open", directoryPath);
        }
        else
        {
            Process.Start("xdg-open", directoryPath);
        }
    }

    public void OpenInTerminal(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            // Prefer Windows Terminal if available, fallback to PowerShell.
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "wt.exe",
                    Arguments = $"-d \"{directoryPath}\"",
                    UseShellExecute = true
                });
                return;
            }
            catch
            {
                // Fall back below.
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoExit",
                WorkingDirectory = directoryPath,
                UseShellExecute = true
            });
        }
        else if (OperatingSystem.IsMacOS())
        {
            Process.Start("open", $"-a Terminal \"{directoryPath}\"");
        }
        else
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "x-terminal-emulator",
                WorkingDirectory = directoryPath,
                UseShellExecute = true
            });
        }
    }

    public void OpenInCodeEditor(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "code",
                Arguments = OperatingSystem.IsWindows()
                    ? $"/c code \"{directoryPath}\""
                    : $"\"{directoryPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch
        {
            // Ignore if VS Code CLI is not installed.
        }
    }
}
