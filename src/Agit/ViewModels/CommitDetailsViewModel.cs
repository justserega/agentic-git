using Agit.Models;
using Agit.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Agit.ViewModels;

public sealed partial class CommitDetailsViewModel : ViewModelBase
{
    private readonly GitWorktreeService _gitService;
    private readonly string _gitDir;
    private readonly string _commitSha;

    public Func<string, Task>? CopyToClipboardAsync { get; set; }
    public Action? CloseRequested { get; set; }

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(AuthorLine))]
    [NotifyPropertyChangedFor(nameof(AuthorDateLine))]
    [NotifyPropertyChangedFor(nameof(CommitterLine))]
    [NotifyPropertyChangedFor(nameof(CommitterDateLine))]
    [NotifyPropertyChangedFor(nameof(HasBody))]
    [NotifyPropertyChangedFor(nameof(ShowProvenanceCard))]
    [NotifyPropertyChangedFor(nameof(ProvenanceTitle))]
    [NotifyPropertyChangedFor(nameof(ProvenanceSubtitle))]
    [NotifyPropertyChangedFor(nameof(HasCherryPickSha))]
    [NotifyPropertyChangedFor(nameof(HasParents))]
    [NotifyPropertyChangedFor(nameof(ParentsHeader))]
    [NotifyPropertyChangedFor(nameof(HasDiffStat))]
    [NotifyPropertyChangedFor(nameof(HasSignature))]
    [NotifyPropertyChangedFor(nameof(SignatureSummary))]
    [NotifyPropertyChangedFor(nameof(HasTrailers))]
    [NotifyPropertyChangedFor(nameof(HasContainedBranches))]
    [NotifyPropertyChangedFor(nameof(ExtraBranchesText))]
    [NotifyPropertyChangedFor(nameof(HasExtraBranches))]
    private CommitDetails? _details;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCopyToast))]
    private string? _copyToast;

    public bool HasDetails => Details is not null;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasCopyToast => !string.IsNullOrWhiteSpace(CopyToast);

    public string WindowTitle => Details is not null
        ? $"Commit · {Details.ShortSha}"
        : $"Commit · {(_commitSha.Length >= 7 ? _commitSha[..7] : _commitSha)}";

    public string AuthorLine => Details is null
        ? string.Empty
        : string.IsNullOrWhiteSpace(Details.AuthorEmail)
            ? Details.AuthorName
            : $"{Details.AuthorName} <{Details.AuthorEmail}>";

    public string AuthorDateLine => FormatFullDate(Details?.AuthorDate);

    public string CommitterLine => Details is null
        ? string.Empty
        : string.IsNullOrWhiteSpace(Details.CommitterEmail)
            ? Details.CommitterName
            : $"{Details.CommitterName} <{Details.CommitterEmail}>";

    public string CommitterDateLine => FormatFullDate(Details?.CommitterDate);

    public bool HasBody => !string.IsNullOrWhiteSpace(Details?.Body);

    public bool HasCherryPickSha => Details?.IsCherryPick == true;

    public bool ShowProvenanceCard => Details is not null
        && (Details.IsCherryPick || Details.CommitterDiffersFromAuthor || Details.DatesDifferSignificantly);

    public string ProvenanceTitle => Details switch
    {
        { IsCherryPick: true } => "Cherry-picked Commit",
        { CommitterDiffersFromAuthor: true } => "Committer Differs from Author",
        { DatesDifferSignificantly: true } => "Rewritten / Cherry-picked / Rebased Commit",
        _ => string.Empty
    };

    public string ProvenanceSubtitle => Details switch
    {
        { IsCherryPick: true } d => $"Original author: {d.AuthorName} · Picked/committed by: {d.CommitterName}",
        { CommitterDiffersFromAuthor: true } d => $"Authored by {d.AuthorName}, committed by {d.CommitterName} (likely cherry-pick, rebase, or merge/squash).",
        { DatesDifferSignificantly: true } d => $"Authored {FormatFullDate(d.AuthorDate)}, committed {FormatFullDate(d.CommitterDate)} (likely cherry-pick or rebase).",
        _ => string.Empty
    };

    public bool HasParents => Details is { ParentShas.Count: > 0 };

    public string ParentsHeader => Details switch
    {
        { ParentShas.Count: > 1 } d => $"Parents ({d.ParentShas.Count} · Merge commit)",
        { ParentShas.Count: 1 } => "Parent",
        _ => "Parent (root commit)"
    };

    public bool HasDiffStat => !string.IsNullOrWhiteSpace(Details?.DiffStatSummary);

    public bool HasSignature => Details?.HasSignature == true;

    public string SignatureSummary
    {
        get
        {
            if (Details is null || !Details.HasSignature)
            {
                return string.Empty;
            }

            var statusText = Details.SignatureStatus switch
            {
                "G" => "Good valid signature",
                "U" => "Good signature (unknown validity)",
                "X" => "Signature expired",
                "Y" => "Signing key expired",
                "R" => "Signing key revoked",
                "E" => "Cannot verify (missing key)",
                "B" => "Bad signature",
                _ => $"Signature status: {Details.SignatureStatus}"
            };

            var parts = new List<string> { statusText };
            if (!string.IsNullOrWhiteSpace(Details.Signer))
            {
                parts.Add(Details.Signer);
            }

            if (!string.IsNullOrWhiteSpace(Details.SigningKey))
            {
                parts.Add($"key {Details.SigningKey}");
            }

            return string.Join(" · ", parts);
        }
    }

    public bool HasTrailers => Details is { Trailers.Count: > 0 };
    public bool HasContainedBranches => Details is { ContainedInBranches.Count: > 0 };
    public bool HasExtraBranches => Details is not null && Details.TotalContainedBranches > Details.ContainedInBranches.Count;
    public string ExtraBranchesText => Details is not null && HasExtraBranches
        ? $"+{Details.TotalContainedBranches - Details.ContainedInBranches.Count} more"
        : string.Empty;

    public CommitDetailsViewModel(GitWorktreeService gitService, string gitDir, string commitSha)
    {
        _gitService = gitService;
        _gitDir = gitDir;
        _commitSha = commitSha;
    }

    public async Task LoadAsync()
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var result = await _gitService.GetCommitDetailsAsync(_gitDir, _commitSha);
            if (result is null)
            {
                ErrorMessage = $"Could not load commit details for {_commitSha}.";
                return;
            }

            Details = result;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    [RelayCommand]
    private Task CopyTextAsync(string? text) => CopyWithFeedbackAsync(text, "Copied to clipboard");

    [RelayCommand]
    private Task CopyFullShaAsync() => CopyWithFeedbackAsync(Details?.FullSha, "Full SHA copied");

    [RelayCommand]
    private Task CopyMessageAsync()
    {
        if (Details is null)
        {
            return Task.CompletedTask;
        }

        var full = string.IsNullOrWhiteSpace(Details.Body)
            ? Details.Subject
            : $"{Details.Subject}\n\n{Details.Body}";
        return CopyWithFeedbackAsync(full, "Commit message copied");
    }

    private async Task CopyWithFeedbackAsync(string? text, string toast)
    {
        if (string.IsNullOrWhiteSpace(text) || CopyToClipboardAsync is null)
        {
            return;
        }

        await CopyToClipboardAsync(text);
        CopyToast = toast;
        await Task.Delay(1800);
        if (CopyToast == toast)
        {
            CopyToast = null;
        }
    }

    private static string FormatFullDate(DateTimeOffset? dt)
    {
        if (dt is null)
        {
            return "—";
        }

        var local = dt.Value.ToLocalTime();
        return $"{local:yyyy-MM-dd HH:mm:ss} ({dt.Value:zzz})";
    }
}
