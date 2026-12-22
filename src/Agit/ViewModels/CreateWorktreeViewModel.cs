using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Agit.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Agit.ViewModels;

public sealed partial class CreateWorktreeViewModel : ViewModelBase
{
    private GitWorktreeService? _gitService;
    private string _repositoryRootPath = string.Empty;
    private bool _customPathEdited;

    public Action<string?>? CloseRequested { get; set; }

    [ObservableProperty]
    private string _branchName = string.Empty;

    [ObservableProperty]
    private string _targetPath = string.Empty;

    [ObservableProperty]
    private bool _createNewBranch = true;

    [ObservableProperty]
    private string? _selectedBaseRef;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isSubmitting;

    public ObservableCollection<string> AvailableBranches { get; } = [];

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
    }

    partial void OnBranchNameChanged(string value)
    {
        ErrorMessage = null;
        if (!_customPathEdited && !string.IsNullOrWhiteSpace(_repositoryRootPath))
        {
            TargetPath = SuggestWorktreePath(_repositoryRootPath, value);
        }
    }

    public void Initialize(GitWorktreeService gitService, string repositoryRootPath, IReadOnlyList<string> branches)
    {
        _gitService = gitService;
        _repositoryRootPath = repositoryRootPath;
        _customPathEdited = false;
        BranchName = "agent/task-1";
        CreateNewBranch = true;
        ErrorMessage = null;
        IsSubmitting = false;

        AvailableBranches.Clear();
        foreach (var branch in branches)
        {
            AvailableBranches.Add(branch);
        }

        SelectedBaseRef = branches.FirstOrDefault(b =>
            b.Equals("main", StringComparison.OrdinalIgnoreCase) ||
            b.Equals("master", StringComparison.OrdinalIgnoreCase) ||
            b.Equals("develop", StringComparison.OrdinalIgnoreCase))
            ?? branches.FirstOrDefault();

        TargetPath = SuggestWorktreePath(repositoryRootPath, BranchName);
    }

    public void InitializeForExistingBranch(
        GitWorktreeService gitService,
        string repositoryRootPath,
        string branchName,
        IReadOnlyList<string> branches)
    {
        _gitService = gitService;
        _repositoryRootPath = repositoryRootPath;
        _customPathEdited = false;
        CreateNewBranch = false;
        BranchName = branchName;
        ErrorMessage = null;
        IsSubmitting = false;

        AvailableBranches.Clear();
        foreach (var branch in branches)
        {
            AvailableBranches.Add(branch);
        }

        SelectedBaseRef = branchName;
        TargetPath = SuggestWorktreePath(repositoryRootPath, branchName);
    }

    public void InitializeForRemoteBranch(
        GitWorktreeService gitService,
        string repositoryRootPath,
        string remoteBranchFullName,
        string localBranchName,
        IReadOnlyList<string> branches)
    {
        _gitService = gitService;
        _repositoryRootPath = repositoryRootPath;
        _customPathEdited = false;
        CreateNewBranch = true;
        BranchName = localBranchName;
        ErrorMessage = null;
        IsSubmitting = false;

        AvailableBranches.Clear();
        foreach (var branch in branches)
        {
            AvailableBranches.Add(branch);
        }

        if (!AvailableBranches.Contains(remoteBranchFullName, StringComparer.Ordinal))
        {
            AvailableBranches.Insert(0, remoteBranchFullName);
        }

        SelectedBaseRef = remoteBranchFullName;
        TargetPath = SuggestWorktreePath(repositoryRootPath, localBranchName);
    }

    public void MarkTargetPathManuallyEdited()
    {
        _customPathEdited = true;
    }

    public void SetTargetFolderFromPicker(string parentFolderPath)
    {
        var segment = SanitizeBranchSegment(BranchName);
        TargetPath = string.IsNullOrWhiteSpace(segment)
            ? parentFolderPath
            : Path.Combine(parentFolderPath, segment);
        _customPathEdited = true;
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!IsSubmitting)
        {
            CloseRequested?.Invoke(null);
        }
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (_gitService is null || string.IsNullOrWhiteSpace(_repositoryRootPath))
        {
            return;
        }

        var branch = BranchName.Trim();
        var targetPath = TargetPath.Trim();

        if (string.IsNullOrWhiteSpace(branch))
        {
            ErrorMessage = "Enter a branch name (e.g. agent/refactor-auth).";
            return;
        }

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            ErrorMessage = "Enter a destination folder path.";
            return;
        }

        IsSubmitting = true;
        ErrorMessage = null;

        try
        {
            var parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                await Task.Run(() => Directory.CreateDirectory(parent));
            }

            var result = await _gitService.AddWorktreeAsync(
                _repositoryRootPath,
                targetPath,
                branch,
                CreateNewBranch,
                SelectedBaseRef);

            if (!result.IsSuccess)
            {
                ErrorMessage = result.CombinedError;
                return;
            }

            CloseRequested?.Invoke(Path.GetFullPath(targetPath));
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    public static string SuggestWorktreePath(string repoRootPath, string branchName)
    {
        var sanitized = SanitizeBranchSegment(branchName);
        var repoName = Path.GetFileName(repoRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var parentDir = Path.GetDirectoryName(repoRootPath) ?? repoRootPath;
        var container = Path.Combine(parentDir, $"{repoName}-worktrees");
        return string.IsNullOrWhiteSpace(sanitized)
            ? container
            : Path.Combine(container, sanitized);
    }

    private static string SanitizeBranchSegment(string branchName)
    {
        if (string.IsNullOrWhiteSpace(branchName))
        {
            return string.Empty;
        }

        var replaced = Regex.Replace(branchName.Trim(), @"[^a-zA-Z0-9._-]+", "-").Trim('-');
        return replaced;
    }
}
