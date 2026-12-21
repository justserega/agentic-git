using System.Diagnostics;
using System.Text;
using Agit.Models;

namespace Agit.Services;

public sealed class GitCliRunner
{
    public Task<GitCommandResult> RunAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default,
        int timeoutMs = 30000,
        bool isReadOnly = true)
    {
        // Always offload Process.Start and stream reading off the UI thread so
        // antivirus/process creation latency on Windows never blocks UI responsiveness.
        return Task.Run(
            () => RunCoreAsync(workingDirectory, arguments, cancellationToken, timeoutMs, isReadOnly),
            cancellationToken);
    }

    private static async Task<GitCommandResult> RunCoreAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        int timeoutMs,
        bool isReadOnly)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // Prevent read-only status/diff commands from taking optional index locks
        // while an AI agent is actively operating inside the same worktree.
        if (isReadOnly)
        {
            startInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        }

        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";

        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("core.quotepath=false");

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                return new GitCommandResult(-1, string.Empty, "Failed to start git process.");
            }
        }
        catch (Exception ex)
        {
            return new GitCommandResult(-1, string.Empty, ex.Message);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return new GitCommandResult(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore kill races.
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new GitCommandResult(-1, string.Empty, $"git command timed out after {timeoutMs}ms.");
        }
    }
}
