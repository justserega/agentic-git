namespace Agit.Models;

public sealed record GitCommandResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool IsSuccess => ExitCode == 0;

    public string CombinedError => string.IsNullOrWhiteSpace(StandardError)
        ? StandardOutput.Trim()
        : StandardError.Trim();
}
