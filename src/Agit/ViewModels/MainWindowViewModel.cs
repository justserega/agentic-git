using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using Agit.Models;
using Agit.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Agit.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly GitWorktreeService _gitService;
    private readonly RepositoryStore _store;
    private readonly ShellLauncher _shell;
    private readonly DispatcherTimer _autoRefreshTimer;
    private readonly DispatcherTimer _autoFetchTimer;
    private readonly HashSet<string> _initialFetchedRepos = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _commitsCts;
    private CancellationTokenSource? _commitFilesCts;
    private CancellationTokenSource? _diffCts;
    private List<WorktreeItemViewModel> _allLoadedWorktrees = [];
    private List<LocalBranchItemViewModel> _allLoadedBranches = [];
    private bool _suppressSelectionReload;
    private bool _suppressWorktreeSelectionSideEffects;
    private bool _suppressBranchSelectionSideEffects;
    private bool _suppressCommitSelectionSideEffects;
    private bool _suppressFileSelectionSideEffects;
    private string? _loadedDiffScopeKey;
    private string? _loadedDiffCommitKey;
    private string? _loadedDiffFilePath;

    public Func<Task<string?>>? PickFolderAsync { get; set; }
    public Func<string, Task>? CopyToClipboardAsync { get; set; }
    public Func<CreateWorktreeViewModel, Task<string?>>? ShowCreateWorktreeDialogAsync { get; set; }
    public Func<CommitDetailsViewModel, Task>? ShowCommitDetailsDialogAsync { get; set; }

    public ObservableCollection<RepositoryItemViewModel> Repositories { get; } = [];
    public ObservableCollection<WorktreeItemViewModel> FilteredWorktrees { get; } = [];
    public ObservableCollection<LocalBranchItemViewModel> FilteredLocalBranches { get; } = [];
    public ObservableCollection<ChangedFileViewModel> ActiveChangedFiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIncomingCommits))]
    [NotifyPropertyChangedFor(nameof(UpcomingSectionTitle))]
    private IReadOnlyList<CommitItemViewModel> _incomingCommits = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommits))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyCommitsMessage))]
    [NotifyPropertyChangedFor(nameof(ShowCommitsLoadingOverlay))]
    private IReadOnlyList<CommitItemViewModel> _commits = [];

    [ObservableProperty]
    private IReadOnlyList<ChangedFileTreeNodeViewModel> _activeChangedFileTree = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiffLines))]
    [NotifyPropertyChangedFor(nameof(ShowDiffLoadingOverlay))]
    private IReadOnlyList<DiffLineViewModel> _diffLines = [];

    public CreateWorktreeViewModel CreateWorktree { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepositories))]
    [NotifyPropertyChangedFor(nameof(CanCreateWorktree))]
    private RepositoryItemViewModel? _selectedRepository;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(HasActiveInspector))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitsBranchLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveIncoming))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingLabel))]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(SelectedWorktreePullLabel))]
    private WorktreeItemViewModel? _selectedWorktree;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(HasActiveInspector))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitsBranchLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveIncoming))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingLabel))]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(SelectedLocalBranchPullLabel))]
    private LocalBranchItemViewModel? _selectedLocalBranch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilesSectionHeader))]
    [NotifyPropertyChangedFor(nameof(EmptyFilesMessage))]
    [NotifyPropertyChangedFor(nameof(HasSelectedRealCommit))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitShaButtonText))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitFullSha))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitAuthor))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitTimestamp))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitFullTimestamp))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitSubject))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitBody))]
    [NotifyPropertyChangedFor(nameof(HasActiveCommitBody))]
    private CommitItemViewModel? _selectedIncomingCommit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilesSectionHeader))]
    [NotifyPropertyChangedFor(nameof(EmptyFilesMessage))]
    [NotifyPropertyChangedFor(nameof(HasSelectedRealCommit))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitShaButtonText))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitFullSha))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitAuthor))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitTimestamp))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitFullTimestamp))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitSubject))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitBody))]
    [NotifyPropertyChangedFor(nameof(HasActiveCommitBody))]
    private CommitItemViewModel? _selectedCommit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveCommitShaButtonText))]
    private bool _isShaCopiedFeedback;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFile))]
    private ChangedFileViewModel? _selectedChangedFile;

    [ObservableProperty]
    private ChangedFileTreeNodeViewModel? _selectedFileTreeNode;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _quickPathInput = string.Empty;

    [ObservableProperty]
    private bool _isQuickAddOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGlobalBusy))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FetchButtonLabel))]
    [NotifyPropertyChangedFor(nameof(IsGlobalBusy))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isFetching;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(SelectedWorktreePullLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedLocalBranchPullLabel))]
    [NotifyPropertyChangedFor(nameof(IsGlobalBusy))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isPulling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyCommitsMessage))]
    [NotifyPropertyChangedFor(nameof(ShowCommitsLoadingOverlay))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isCommitsLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyFilesMessage))]
    [NotifyPropertyChangedFor(nameof(ShowFilesLoadingOverlay))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isCommitFilesLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDiffLoadingOverlay))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isDiffLoading;

    [ObservableProperty]
    private bool _autoRefreshEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeToggleLabel))]
    private bool _isDarkTheme;

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty]
    private string _lastRefreshedText = "Never";

    [ObservableProperty]
    private int _totalWorktreesCount;

    [ObservableProperty]
    private int _linkedWorktreesCount;

    [ObservableProperty]
    private int _dirtyWorktreesCount;

    [ObservableProperty]
    private int _agentWorktreesCount;

    [ObservableProperty]
    private int _totalLocalBranchesCount;

    [ObservableProperty]
    private bool _isCreatePanelOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingRemove))]
    private WorktreeItemViewModel? _pendingRemoveWorktree;

    [ObservableProperty]
    private bool _forceRemoveWorktree;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingDeleteBranch))]
    private LocalBranchItemViewModel? _pendingDeleteBranch;

    [ObservableProperty]
    private bool _forceDeleteBranch;

    public IReadOnlyList<WorktreeItemViewModel> AllWorktrees => _allLoadedWorktrees;
    public bool HasRepositories => Repositories.Count > 0;
    public bool HasSelectedWorktree => SelectedWorktree is not null;
    public bool HasSelectedLocalBranch => SelectedLocalBranch is not null && SelectedWorktree is null;
    public bool HasActiveInspector => SelectedWorktree is not null || SelectedLocalBranch is not null;
    public bool HasActiveChangedFiles => ActiveChangedFiles.Count > 0;
    public int ActiveChangedFilesCount => ActiveChangedFiles.Count;
    public bool HasIncomingCommits => IncomingCommits.Count > 0;
    public string UpcomingSectionTitle => $"↓ UPCOMING ({IncomingCommits.Count})";
    public bool HasCommits => Commits.Count > 0;
    private CommitItemViewModel? ActiveSelectedCommit => SelectedIncomingCommit ?? SelectedCommit;
    public bool HasDiffLines => DiffLines.Count > 0;
    public bool IsGlobalBusy => IsLoading || IsFetching || IsPulling;
    public bool IsAnyBusy => IsGlobalBusy || IsCommitsLoading || IsCommitFilesLoading || IsDiffLoading;
    public bool ShowEmptyCommitsMessage => !HasCommits && !IsCommitsLoading;
    public bool ShowCommitsLoadingOverlay => IsCommitsLoading && !HasCommits;
    public bool ShowEmptyFilesMessage => !HasActiveChangedFiles && !IsCommitFilesLoading && !IsCommitsLoading;
    public bool ShowFilesLoadingOverlay => (IsCommitFilesLoading || IsCommitsLoading) && !HasActiveChangedFiles;
    public bool ShowDiffLoadingOverlay => IsDiffLoading && !HasDiffLines;
    public string SelectedWorktreePullLabel => IsPulling ? "Pulling..." : SelectedWorktree?.PullButtonLabel ?? "Pull";
    public string SelectedLocalBranchPullLabel => IsPulling ? "Pulling..." : SelectedLocalBranch?.PullButtonLabel ?? "Pull";
    public bool HasSelectedFile => SelectedChangedFile is not null;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasPendingRemove => PendingRemoveWorktree is not null;
    public bool HasPendingDeleteBranch => PendingDeleteBranch is not null;
    public bool CanCreateWorktree => SelectedRepository is not null;
    public bool HasFilteredWorktrees => FilteredWorktrees.Count > 0;
    public bool HasFilteredLocalBranches => FilteredLocalBranches.Count > 0;

    public string ActiveCommitsBranchLabel => SelectedWorktree?.BranchName
        ?? SelectedLocalBranch?.Name
        ?? string.Empty;

    public string FilesSectionHeader => ActiveSelectedCommit switch
    {
        { IsUncommitted: true } => "NOT COMMITTED FILES",
        { IsIncoming: true } => "UPCOMING FILES",
        { } => "COMMIT FILES",
        _ => "CHANGED FILES"
    };

    public bool HasSelectedRealCommit => ActiveSelectedCommit is { IsUncommitted: false };

    public string ActiveCommitFullSha => ActiveSelectedCommit is { IsUncommitted: false } c
        ? c.FullSha
        : string.Empty;

    public string ActiveCommitShaButtonText => IsShaCopiedFeedback
        ? "Copied ✓"
        : ActiveSelectedCommit is { IsUncommitted: false } c
            ? c.ShortSha
            : string.Empty;

    public string ActiveCommitAuthor => ActiveSelectedCommit is { IsUncommitted: false } c
        ? c.Author
        : string.Empty;

    public string ActiveCommitTimestamp => ActiveSelectedCommit is { IsUncommitted: false, Model.Date: { } dt }
        ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
        : "—";

    public string ActiveCommitFullTimestamp => ActiveSelectedCommit is { IsUncommitted: false, Model.Date: { } dt }
        ? $"{dt.ToLocalTime():yyyy-MM-dd HH:mm:ss} ({dt:zzz})"
        : "—";

    public string ActiveCommitSubject => ActiveSelectedCommit is { IsUncommitted: false } c
        ? c.Subject
        : string.Empty;

    public string ActiveCommitBody => ActiveSelectedCommit is { IsUncommitted: false } c
        ? c.Model.Body
        : string.Empty;

    public bool HasActiveCommitBody => !string.IsNullOrWhiteSpace(ActiveCommitBody);

    public int ActiveIncomingCount => SelectedWorktree?.BehindCount ?? SelectedLocalBranch?.BehindCount ?? 0;
    public bool HasActiveIncoming => ActiveIncomingCount > 0;
    public string ActiveIncomingLabel => $"↓{ActiveIncomingCount} incoming";
    public string FetchButtonLabel => IsFetching ? "Fetching..." : "Fetch";
    public bool CanPullSelectedWorktree => !IsPulling && SelectedWorktree is { CanPull: true };
    public bool CanPullSelectedLocalBranch => !IsPulling && SelectedLocalBranch is { CanPull: true };

    public string EmptyFilesMessage => ActiveSelectedCommit?.IsUncommitted == true
        ? "Working tree is clean."
        : "No changed files in this commit.";

    public string ThemeToggleLabel => IsDarkTheme ? "Light" : "Dark";

    private string? ActiveGitDirectory => SelectedWorktree?.Path ?? SelectedRepository?.RootPath;
    private string? ActiveScopeKey => SelectedWorktree is not null
        ? $"wt:{SelectedWorktree.Path}"
        : SelectedLocalBranch is not null
            ? $"branch:{SelectedRepository?.RootPath}|{SelectedLocalBranch.Name}"
            : null;

    public MainWindowViewModel()
        : this(new GitWorktreeService(), new RepositoryStore(), new ShellLauncher())
    {
    }

    public MainWindowViewModel(GitWorktreeService gitService, RepositoryStore store, ShellLauncher shell)
    {
        _gitService = gitService;
        _store = store;
        _shell = shell;

        _autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _autoRefreshTimer.Tick += async (_, _) =>
        {
            if (AutoRefreshEnabled && !IsLoading && !IsFetching && !IsPulling && !IsCreatePanelOpen && SelectedRepository is not null)
            {
                await RefreshWorktreesAsync(silent: true);
            }
        };

        _autoFetchTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _autoFetchTimer.Tick += async (_, _) =>
        {
            if (AutoRefreshEnabled && !IsFetching && !IsPulling && SelectedRepository is not null)
            {
                await FetchRepositoryInternalAsync(SelectedRepository, silent: true);
            }
        };
    }

    public async Task InitializeAsync()
    {
        var state = _store.Load();
        AutoRefreshEnabled = state.AutoRefreshEnabled;
        IsDarkTheme = state.IsDarkTheme;
        ApplyTheme();

        Repositories.Clear();
        foreach (var repo in state.Repositories.Where(r => Directory.Exists(r.RootPath)))
        {
            Repositories.Add(new RepositoryItemViewModel(repo));
        }

        OnPropertyChanged(nameof(HasRepositories));

        if (Repositories.Count == 0)
        {
            var cwdRoot = await _gitService.ResolveRepositoryRootAsync(Environment.CurrentDirectory);
            if (!string.IsNullOrWhiteSpace(cwdRoot))
            {
                AddRepositoryInternal(cwdRoot, selectAfterAdd: false);
            }
        }

        if (Repositories.Count > 0)
        {
            var initial = Repositories.FirstOrDefault(r =>
                r.RootPath.Equals(state.LastSelectedRepositoryPath, StringComparison.OrdinalIgnoreCase))
                ?? Repositories[0];

            _suppressSelectionReload = true;
            SelectedRepository = initial;
            _suppressSelectionReload = false;

            await RefreshWorktreesAsync();
            _ = RefreshInactiveTabCountsAsync();
        }

        SaveState();

        if (AutoRefreshEnabled)
        {
            _autoRefreshTimer.Start();
            _autoFetchTimer.Start();
        }

        if (SelectedRepository is not null)
        {
            _ = TriggerInitialFetchIfNeededAsync(SelectedRepository);
        }
    }

    partial void OnSelectedRepositoryChanged(RepositoryItemViewModel? value)
    {
        foreach (var repo in Repositories)
        {
            repo.IsSelected = ReferenceEquals(repo, value);
        }

        PendingRemoveWorktree = null;
        PendingDeleteBranch = null;
        IsCreatePanelOpen = false;
        SaveState();

        if (!_suppressSelectionReload && value is not null)
        {
            _ = RefreshWorktreesAsync();
            _ = TriggerInitialFetchIfNeededAsync(value);
        }
    }

    partial void OnSearchQueryChanged(string value)
    {
        ApplyFilters();
    }

    partial void OnAutoRefreshEnabledChanged(bool value)
    {
        if (value)
        {
            _autoRefreshTimer.Start();
            _autoFetchTimer.Start();
        }
        else
        {
            _autoRefreshTimer.Stop();
            _autoFetchTimer.Stop();
        }

        SaveState();
    }

    partial void OnSelectedWorktreeChanged(WorktreeItemViewModel? value)
    {
        if (_suppressWorktreeSelectionSideEffects)
        {
            return;
        }

        if (value is not null)
        {
            _suppressBranchSelectionSideEffects = true;
            try
            {
                SelectedLocalBranch = null;
            }
            finally
            {
                _suppressBranchSelectionSideEffects = false;
            }

            PendingRemoveWorktree = null;
            PendingDeleteBranch = null;
            IsCommitsLoading = true;
            ClearCommitAndDiffState();
            _ = LoadCommitsForActiveSelectionAsync(silent: false);
        }
        else if (SelectedLocalBranch is null)
        {
            ClearCommitAndDiffState();
        }
    }

    partial void OnSelectedLocalBranchChanged(LocalBranchItemViewModel? value)
    {
        if (_suppressBranchSelectionSideEffects)
        {
            return;
        }

        if (value is not null)
        {
            _suppressWorktreeSelectionSideEffects = true;
            try
            {
                SelectedWorktree = null;
            }
            finally
            {
                _suppressWorktreeSelectionSideEffects = false;
            }

            PendingRemoveWorktree = null;
            PendingDeleteBranch = null;
            IsCommitsLoading = true;
            ClearCommitAndDiffState();
            _ = LoadCommitsForActiveSelectionAsync(silent: false);
        }
        else if (SelectedWorktree is null)
        {
            ClearCommitAndDiffState();
        }
    }

    partial void OnSelectedIncomingCommitChanged(CommitItemViewModel? value)
    {
        if (_suppressCommitSelectionSideEffects)
        {
            return;
        }

        if (value is not null)
        {
            _suppressCommitSelectionSideEffects = true;
            try
            {
                SelectedCommit = null;
            }
            finally
            {
                _suppressCommitSelectionSideEffects = false;
            }

            _ = LoadFilesForSelectedCommitAsync(value, silent: false);
        }
    }

    partial void OnSelectedCommitChanged(CommitItemViewModel? value)
    {
        if (_suppressCommitSelectionSideEffects)
        {
            return;
        }

        if (value is not null)
        {
            _suppressCommitSelectionSideEffects = true;
            try
            {
                SelectedIncomingCommit = null;
            }
            finally
            {
                _suppressCommitSelectionSideEffects = false;
            }

            _ = LoadFilesForSelectedCommitAsync(value, silent: false);
        }
    }

    partial void OnSelectedChangedFileChanged(ChangedFileViewModel? value)
    {
        if (_suppressFileSelectionSideEffects)
        {
            return;
        }

        _ = LoadDiffForSelectedFileAsync(value, silent: false);
    }

    partial void OnSelectedFileTreeNodeChanged(ChangedFileTreeNodeViewModel? value)
    {
        if (_suppressFileSelectionSideEffects)
        {
            return;
        }

        if (value?.File is not null)
        {
            SelectedChangedFile = value.File;
        }
    }

    [RelayCommand]
    private void SelectRepository(RepositoryItemViewModel? repo)
    {
        if (repo is not null)
        {
            SelectedRepository = repo;
        }
    }

    [RelayCommand]
    private void OpenRepositoryInExplorer(RepositoryItemViewModel? repo)
    {
        if (repo is not null && Directory.Exists(repo.RootPath))
        {
            _shell.OpenInFileManager(repo.RootPath);
            StatusMessage = $"Opened Explorer at {repo.DisplayName}";
        }
    }

    [RelayCommand]
    private async Task CopyRepositoryPathAsync(RepositoryItemViewModel? repo)
    {
        if (repo is null || CopyToClipboardAsync is null)
        {
            return;
        }

        await CopyToClipboardAsync(repo.RootPath);
        StatusMessage = $"Copied path: {repo.RootPath}";
    }

    [RelayCommand]
    private async Task OpenBranchAsWorktreeAsync(LocalBranchItemViewModel? branch)
    {
        var targetBranch = branch ?? SelectedLocalBranch;
        var targetRepo = SelectedRepository;
        if (targetBranch is null || targetRepo is null || !targetBranch.CanOpenAsWorktree)
        {
            return;
        }

        ErrorMessage = null;
        var branches = await _gitService.GetBranchesAsync(targetRepo.RootPath);
        CreateWorktree.InitializeForExistingBranch(_gitService, targetRepo.RootPath, targetBranch.Name, branches);
        await RunCreateWorktreeModalAsync();
    }

    [RelayCommand]
    private void JumpToBranchWorktree(LocalBranchItemViewModel? branch)
    {
        var targetBranch = branch ?? SelectedLocalBranch;
        if (targetBranch is null || string.IsNullOrWhiteSpace(targetBranch.CheckedOutWorktreePath))
        {
            return;
        }

        var wt = FilteredWorktrees.FirstOrDefault(w =>
            w.Path.Equals(targetBranch.CheckedOutWorktreePath, StringComparison.OrdinalIgnoreCase));

        if (wt is null)
        {
            SearchQuery = string.Empty;
            wt = FilteredWorktrees.FirstOrDefault(w =>
                w.Path.Equals(targetBranch.CheckedOutWorktreePath, StringComparison.OrdinalIgnoreCase));
        }

        if (wt is not null)
        {
            SelectedWorktree = wt;
        }
    }

    [RelayCommand]
    private async Task CopySelectedBranchNameAsync(LocalBranchItemViewModel? branch)
    {
        var targetBranch = branch ?? SelectedLocalBranch;
        if (targetBranch is null || CopyToClipboardAsync is null)
        {
            return;
        }

        await CopyToClipboardAsync(targetBranch.Name);
        StatusMessage = $"Copied branch name: {targetBranch.Name}";
    }

    [RelayCommand]
    private async Task CopyActiveCommitShaAsync()
    {
        var commit = ActiveSelectedCommit;
        if (commit is null || commit.IsUncommitted || CopyToClipboardAsync is null)
        {
            return;
        }

        await CopyToClipboardAsync(commit.FullSha);
        IsShaCopiedFeedback = true;
        var copiedSha = commit.FullSha;
        await Task.Delay(1500);
        if (ActiveSelectedCommit?.FullSha == copiedSha)
        {
            IsShaCopiedFeedback = false;
        }
    }

    [RelayCommand]
    private async Task OpenActiveCommitDetailsAsync()
    {
        var commit = ActiveSelectedCommit;
        var gitDir = ActiveGitDirectory;
        if (commit is null || commit.IsUncommitted || string.IsNullOrWhiteSpace(gitDir) || ShowCommitDetailsDialogAsync is null)
        {
            return;
        }

        var vm = new CommitDetailsViewModel(_gitService, gitDir, commit.FullSha);
        await ShowCommitDetailsDialogAsync(vm);
    }

    [RelayCommand]
    private void ToggleQuickAdd()
    {
        IsQuickAddOpen = !IsQuickAddOpen;
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
        ApplyTheme();
        SaveState();
    }

    [RelayCommand]
    private async Task AddRepositoryViaPickerAsync()
    {
        if (PickFolderAsync is null)
        {
            return;
        }

        var folder = await PickFolderAsync();
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        await AddRepositoryFromPathAsync(folder);
    }

    [RelayCommand]
    private async Task AddRepositoryFromQuickInputAsync()
    {
        if (string.IsNullOrWhiteSpace(QuickPathInput))
        {
            return;
        }

        var path = QuickPathInput.Trim().Trim('"');
        if (await AddRepositoryFromPathAsync(path))
        {
            QuickPathInput = string.Empty;
            IsQuickAddOpen = false;
        }
    }

    [RelayCommand]
    private async Task ScanWorkspaceFolderAsync()
    {
        if (PickFolderAsync is null)
        {
            return;
        }

        var folder = await PickFolderAsync();
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        ErrorMessage = null;
        IsLoading = true;
        StatusMessage = $"Scanning {folder} for Git repositories...";

        try
        {
            var found = await _gitService.ScanFolderForRepositoriesAsync(folder);
            if (found.Count == 0)
            {
                ErrorMessage = $"No Git repositories found in \"{folder}\".";
                StatusMessage = "Scan finished: 0 repositories found";
                return;
            }

            var addedCount = 0;
            foreach (var repoRoot in found)
            {
                if (AddRepositoryInternal(repoRoot, selectAfterAdd: false))
                {
                    addedCount++;
                }
            }

            if (SelectedRepository is null && Repositories.Count > 0)
            {
                _suppressSelectionReload = true;
                SelectedRepository = Repositories[0];
                _suppressSelectionReload = false;
            }

            SaveState();
            StatusMessage = $"Discovered {found.Count} repo(s), added {addedCount} new.";
            await RefreshWorktreesAsync();
            _ = RefreshInactiveTabCountsAsync();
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
    private void RemoveRepository(RepositoryItemViewModel? repo)
    {
        if (repo is null)
        {
            return;
        }

        var idx = Repositories.IndexOf(repo);
        var wasSelected = ReferenceEquals(SelectedRepository, repo);
        Repositories.Remove(repo);
        OnPropertyChanged(nameof(HasRepositories));

        if (wasSelected)
        {
            if (Repositories.Count > 0)
            {
                var nextIdx = Math.Clamp(idx, 0, Repositories.Count - 1);
                SelectedRepository = Repositories[nextIdx];
            }
            else
            {
                SelectedRepository = null;
            }
        }

        if (Repositories.Count == 0)
        {
            _allLoadedWorktrees.Clear();
            _allLoadedBranches.Clear();
            FilteredWorktrees.Clear();
            FilteredLocalBranches.Clear();
            SelectedWorktree = null;
            SelectedLocalBranch = null;
            ClearCommitAndDiffState();
            UpdateCounters();
        }

        SaveState();
    }

    [RelayCommand]
    private Task RefreshAsync() => RefreshWorktreesAsync(silent: false);

    [RelayCommand]
    private async Task FetchActiveRepositoryAsync()
    {
        if (SelectedRepository is null || IsFetching)
        {
            return;
        }

        await FetchRepositoryInternalAsync(SelectedRepository, silent: false);
    }

    [RelayCommand]
    private async Task PullSelectedWorktreeAsync()
    {
        var worktree = SelectedWorktree;
        if (worktree is null || !worktree.CanPull || IsPulling)
        {
            return;
        }

        ErrorMessage = null;
        IsPulling = true;
        StatusMessage = $"Pulling {worktree.BranchName} in {worktree.WorktreeAlias}...";

        try
        {
            var result = await _gitService.PullWorktreeAsync(worktree.Path);
            if (!result.IsSuccess)
            {
                ErrorMessage = result.CombinedError;
                StatusMessage = $"Pull failed for {worktree.BranchName}";
                return;
            }

            var output = result.StandardOutput.Trim();
            StatusMessage = string.IsNullOrWhiteSpace(output)
                ? $"Pulled {worktree.BranchName}."
                : $"Pull {worktree.BranchName}: {output.Split('\n')[0].Trim()}";

            await RefreshWorktreesAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Pull failed";
        }
        finally
        {
            IsPulling = false;
        }
    }

    [RelayCommand]
    private async Task PullSelectedLocalBranchAsync()
    {
        var branch = SelectedLocalBranch;
        var repo = SelectedRepository;
        if (branch is null || repo is null || !branch.CanPull || IsPulling)
        {
            return;
        }

        ErrorMessage = null;
        IsPulling = true;
        StatusMessage = $"Pulling local branch {branch.Name}...";

        try
        {
            var result = await _gitService.PullLocalBranchAsync(
                repo.RootPath,
                branch.Name,
                branch.CheckedOutWorktreePath);

            if (!result.IsSuccess)
            {
                ErrorMessage = result.CombinedError;
                StatusMessage = $"Pull failed for {branch.Name}";
                return;
            }

            StatusMessage = $"Updated branch {branch.Name} from {branch.UpstreamBranch ?? "remote"}.";
            await RefreshWorktreesAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Pull failed";
        }
        finally
        {
            IsPulling = false;
        }
    }

    private async Task TriggerInitialFetchIfNeededAsync(RepositoryItemViewModel repo)
    {
        if (!_initialFetchedRepos.Add(repo.RootPath))
        {
            return;
        }

        await FetchRepositoryInternalAsync(repo, silent: true);
    }

    private async Task FetchRepositoryInternalAsync(RepositoryItemViewModel repo, bool silent)
    {
        if (IsFetching)
        {
            return;
        }

        IsFetching = true;
        if (!silent)
        {
            ErrorMessage = null;
            StatusMessage = $"Fetching remotes for {repo.DisplayName}...";
        }

        try
        {
            var result = await _gitService.FetchAsync(repo.RootPath);
            if (!result.IsSuccess)
            {
                if (!silent)
                {
                    ErrorMessage = result.CombinedError;
                    StatusMessage = "Fetch failed";
                }

                return;
            }

            if (ReferenceEquals(SelectedRepository, repo))
            {
                await RefreshWorktreesAsync(silent: silent);
            }

            if (!silent)
            {
                StatusMessage = $"Fetched remotes for {repo.DisplayName}.";
            }
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                ErrorMessage = ex.Message;
                StatusMessage = "Fetch failed";
            }
        }
        finally
        {
            IsFetching = false;
        }
    }

    [RelayCommand]
    private async Task OpenCreateWorktreePanelAsync()
    {
        var targetRepo = SelectedRepository;
        if (targetRepo is null)
        {
            return;
        }

        ErrorMessage = null;
        var branches = await _gitService.GetBranchesAsync(targetRepo.RootPath);
        CreateWorktree.Initialize(_gitService, targetRepo.RootPath, branches);
        await RunCreateWorktreeModalAsync();
    }

    private async Task RunCreateWorktreeModalAsync()
    {
        if (ShowCreateWorktreeDialogAsync is null)
        {
            return;
        }

        IsCreatePanelOpen = true;
        string? createdPath;
        try
        {
            createdPath = await ShowCreateWorktreeDialogAsync(CreateWorktree);
        }
        finally
        {
            IsCreatePanelOpen = false;
        }

        if (string.IsNullOrWhiteSpace(createdPath))
        {
            return;
        }

        StatusMessage = $"Created worktree at {createdPath}";
        await RefreshWorktreesAsync();

        var created = FilteredWorktrees.FirstOrDefault(w =>
            w.Path.Equals(createdPath, StringComparison.OrdinalIgnoreCase));
        if (created is not null)
        {
            SelectedWorktree = created;
        }
    }

    [RelayCommand]
    private void RequestRemoveWorktree(WorktreeItemViewModel? worktree)
    {
        var target = worktree ?? SelectedWorktree;
        if (target is null || !target.CanRemove)
        {
            return;
        }

        PendingDeleteBranch = null;
        PendingRemoveWorktree = target;
        ForceRemoveWorktree = target.IsDirty;
    }

    [RelayCommand]
    private void CancelRemoveWorktree()
    {
        PendingRemoveWorktree = null;
        ForceRemoveWorktree = false;
    }

    [RelayCommand]
    private async Task ConfirmRemoveWorktreeAsync()
    {
        var target = PendingRemoveWorktree;
        if (target is null)
        {
            return;
        }

        ErrorMessage = null;
        IsLoading = true;
        try
        {
            var result = await _gitService.RemoveWorktreeAsync(
                target.RepositoryRootPath,
                target.Path,
                ForceRemoveWorktree);

            if (!result.IsSuccess)
            {
                ErrorMessage = result.CombinedError;
                return;
            }

            PendingRemoveWorktree = null;
            StatusMessage = $"Removed worktree \"{target.SidebarLabel}\".";
            await RefreshWorktreesAsync();
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task CheckoutBranchInWorktreeAsync(LocalBranchItemViewModel branch, WorktreeItemViewModel worktree)
    {
        if (IsGlobalBusy || worktree.IsBare || !worktree.DirectoryExists)
        {
            return;
        }

        ErrorMessage = null;
        PendingRemoveWorktree = null;
        PendingDeleteBranch = null;
        IsLoading = true;
        StatusMessage = $"Checking out \"{branch.Name}\" in {worktree.WorktreeAlias}...";

        string? errorToShow = null;
        try
        {
            var result = await _gitService.CheckoutBranchInWorktreeAsync(worktree.Path, branch.Name);
            if (!result.IsSuccess)
            {
                errorToShow = result.CombinedError;
            }
            else
            {
                StatusMessage = $"Checked out \"{branch.Name}\" in {worktree.WorktreeAlias}.";
            }
        }
        catch (Exception ex)
        {
            errorToShow = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }

        await RefreshWorktreesAsync();

        if (!string.IsNullOrWhiteSpace(errorToShow))
        {
            ErrorMessage = errorToShow;
            StatusMessage = $"Checkout failed for \"{branch.Name}\"";
            return;
        }

        var updated = FilteredWorktrees.FirstOrDefault(w =>
            w.Path.Equals(worktree.Path, StringComparison.OrdinalIgnoreCase));
        if (updated is not null)
        {
            SelectedWorktree = updated;
        }
    }

    public async Task MergeBranchIntoWorktreeAsync(LocalBranchItemViewModel branch, WorktreeItemViewModel worktree)
    {
        if (IsGlobalBusy || worktree.IsBare || !worktree.DirectoryExists)
        {
            return;
        }

        ErrorMessage = null;
        PendingRemoveWorktree = null;
        PendingDeleteBranch = null;
        IsLoading = true;
        StatusMessage = $"Merging \"{branch.Name}\" into {worktree.WorktreeAlias} ({worktree.BranchName})...";

        string? errorToShow = null;
        try
        {
            var result = await _gitService.MergeBranchIntoWorktreeAsync(worktree.Path, branch.Name);
            if (!result.IsSuccess)
            {
                errorToShow = result.CombinedError;
            }
            else
            {
                var summaryLine = result.StandardOutput
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault()?.Trim();
                StatusMessage = string.IsNullOrWhiteSpace(summaryLine)
                    ? $"Merged \"{branch.Name}\" into {worktree.WorktreeAlias} ({worktree.BranchName})."
                    : $"Merge into {worktree.WorktreeAlias}: {summaryLine}";
            }
        }
        catch (Exception ex)
        {
            errorToShow = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }

        await RefreshWorktreesAsync();

        var updated = FilteredWorktrees.FirstOrDefault(w =>
            w.Path.Equals(worktree.Path, StringComparison.OrdinalIgnoreCase));
        if (updated is not null)
        {
            SelectedWorktree = updated;
        }

        if (!string.IsNullOrWhiteSpace(errorToShow))
        {
            ErrorMessage = errorToShow;
            StatusMessage = $"Merge of \"{branch.Name}\" into {worktree.WorktreeAlias} had errors";
        }
    }

    [RelayCommand]
    private void RequestDeleteLocalBranch(LocalBranchItemViewModel? branch)
    {
        var target = branch ?? SelectedLocalBranch;
        if (target is null || target.IsCheckedOutInWorktree)
        {
            return;
        }

        ErrorMessage = null;
        PendingRemoveWorktree = null;
        PendingDeleteBranch = target;
        ForceDeleteBranch = false;
    }

    [RelayCommand]
    private void CancelDeleteLocalBranch()
    {
        PendingDeleteBranch = null;
        ForceDeleteBranch = false;
    }

    [RelayCommand]
    private async Task ConfirmDeleteLocalBranchAsync()
    {
        var target = PendingDeleteBranch;
        if (target is null)
        {
            return;
        }

        ErrorMessage = null;
        IsLoading = true;
        string? errorToShow = null;
        var deleted = false;

        try
        {
            var result = await _gitService.DeleteLocalBranchAsync(
                target.RepositoryRootPath,
                target.Name,
                ForceDeleteBranch);

            if (!result.IsSuccess)
            {
                errorToShow = result.CombinedError;
                if (!ForceDeleteBranch &&
                    errorToShow.Contains("not fully merged", StringComparison.OrdinalIgnoreCase))
                {
                    ForceDeleteBranch = true;
                }
            }
            else
            {
                deleted = true;
                PendingDeleteBranch = null;
                ForceDeleteBranch = false;
                StatusMessage = $"Deleted local branch \"{target.Name}\".";
            }
        }
        catch (Exception ex)
        {
            errorToShow = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }

        if (deleted)
        {
            await RefreshWorktreesAsync();
        }
        else if (!string.IsNullOrWhiteSpace(errorToShow))
        {
            ErrorMessage = errorToShow;
        }
    }

    [RelayCommand]
    private async Task ToggleLockWorktreeAsync(WorktreeItemViewModel? worktree)
    {
        var target = worktree ?? SelectedWorktree;
        if (target is null || target.IsMain)
        {
            return;
        }

        ErrorMessage = null;
        var nextLocked = !target.IsLocked;
        var result = await _gitService.SetWorktreeLockAsync(
            target.RepositoryRootPath,
            target.Path,
            nextLocked,
            nextLocked ? "Locked from Agit" : null);

        if (!result.IsSuccess)
        {
            ErrorMessage = result.CombinedError;
            return;
        }

        StatusMessage = nextLocked
            ? $"Locked worktree \"{target.Name}\"."
            : $"Unlocked worktree \"{target.Name}\".";
        await RefreshWorktreesAsync();
    }

    [RelayCommand]
    private async Task PruneWorktreesAsync()
    {
        var repo = SelectedRepository;
        if (repo is null)
        {
            return;
        }

        ErrorMessage = null;
        var result = await _gitService.PruneWorktreesAsync(repo.RootPath);
        if (!result.IsSuccess)
        {
            ErrorMessage = result.CombinedError;
            return;
        }

        StatusMessage = "Pruned stale worktree metadata.";
        await RefreshWorktreesAsync();
    }

    [RelayCommand]
    private void OpenSelectedInTerminal(WorktreeItemViewModel? worktree)
    {
        var target = worktree ?? SelectedWorktree;
        if (target is not null && target.DirectoryExists)
        {
            _shell.OpenInTerminal(target.Path);
            StatusMessage = $"Opened terminal in {target.Name}";
        }
    }

    [RelayCommand]
    private void OpenSelectedInExplorer(WorktreeItemViewModel? worktree)
    {
        var target = worktree ?? SelectedWorktree;
        if (target is not null && target.DirectoryExists)
        {
            _shell.OpenInFileManager(target.Path);
            StatusMessage = $"Opened Explorer at {target.Name}";
        }
    }

    [RelayCommand]
    private void OpenSelectedInCode(WorktreeItemViewModel? worktree)
    {
        var target = worktree ?? SelectedWorktree;
        if (target is not null && target.DirectoryExists)
        {
            _shell.OpenInCodeEditor(target.Path);
            StatusMessage = $"Opened VS Code at {target.Name}";
        }
    }

    [RelayCommand]
    private async Task CopySelectedPathAsync(WorktreeItemViewModel? worktree)
    {
        var target = worktree ?? SelectedWorktree;
        if (target is null || CopyToClipboardAsync is null)
        {
            return;
        }

        await CopyToClipboardAsync(target.Path);
        StatusMessage = $"Copied path: {target.Path}";
    }

    [RelayCommand]
    private void DismissError()
    {
        ErrorMessage = null;
    }

    private async Task<bool> AddRepositoryFromPathAsync(string folderPath)
    {
        ErrorMessage = null;
        var (root, error) = await _gitService.ResolveRepositoryRootWithErrorAsync(folderPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            ErrorMessage = error ?? $"\"{folderPath}\" is not a Git repository (or Git worktree).";
            return false;
        }

        AddRepositoryInternal(root, selectAfterAdd: true);
        SaveState();
        await RefreshWorktreesAsync();
        return true;
    }

    private bool AddRepositoryInternal(string repoRootPath, bool selectAfterAdd)
    {
        var existing = Repositories.FirstOrDefault(r =>
            r.RootPath.Equals(repoRootPath, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            if (selectAfterAdd)
            {
                SelectedRepository = existing;
            }

            return false;
        }

        var name = Path.GetFileName(repoRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name))
        {
            name = repoRootPath;
        }

        var item = new RepositoryItemViewModel(new RepositoryEntry(repoRootPath, name, DateTimeOffset.UtcNow));
        Repositories.Add(item);
        OnPropertyChanged(nameof(HasRepositories));

        if (selectAfterAdd)
        {
            _suppressSelectionReload = true;
            SelectedRepository = item;
            _suppressSelectionReload = false;
        }

        return true;
    }

    private async Task RefreshInactiveTabCountsAsync()
    {
        var others = Repositories.Where(r => !ReferenceEquals(r, SelectedRepository)).ToList();
        foreach (var repo in others)
        {
            try
            {
                var items = await _gitService.GetWorktreesAsync(repo.RootPath);
                repo.WorktreeCount = items.Count;
                repo.DirtyWorktreeCount = items.Count(w => w.IsDirty);
            }
            catch
            {
                // Ignore background badge refresh errors for inactive tabs.
            }
        }
    }

    private async Task RefreshWorktreesAsync(bool silent = false)
    {
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = new CancellationTokenSource();
        var ct = _refreshCts.Token;

        var repo = SelectedRepository;
        if (repo is null)
        {
            _allLoadedWorktrees.Clear();
            _allLoadedBranches.Clear();
            FilteredWorktrees.Clear();
            FilteredLocalBranches.Clear();
            SelectedWorktree = null;
            SelectedLocalBranch = null;
            ClearCommitAndDiffState();
            UpdateCounters();
            return;
        }

        if (!silent)
        {
            IsLoading = true;
            ErrorMessage = null;
            StatusMessage = $"Loading worktrees & branches for {repo.DisplayName}...";
        }

        var prevWorktreePath = SelectedWorktree?.Path;
        var prevBranchName = SelectedLocalBranch?.Name;
        var prevCommitKey = ActiveSelectedCommit?.Key;
        var prevFilePath = SelectedChangedFile?.RelativePath;

        try
        {
            var worktreesTask = _gitService.GetWorktreesAsync(repo.RootPath, ct);
            var branchesTask = _gitService.GetLocalBranchesAsync(repo.RootPath, ct);
            await Task.WhenAll(worktreesTask, branchesTask);
            ct.ThrowIfCancellationRequested();

            var items = worktreesTask.Result;
            var localBranches = branchesTask.Result;

            repo.WorktreeCount = items.Count;
            repo.DirtyWorktreeCount = items.Count(w => w.IsDirty);

            _allLoadedWorktrees = items
                .Select(wt => new WorktreeItemViewModel(wt, repo.RootPath, repo.DisplayName))
                .OrderBy(w => w.IsMain ? 0 : 1)
                .ThenBy(w => w.WorktreeAlias, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var worktreeByBranch = new Dictionary<string, WorktreeItemViewModel>(StringComparer.Ordinal);
            foreach (var wt in _allLoadedWorktrees)
            {
                if (!wt.IsDetached && !wt.IsBare && !string.IsNullOrWhiteSpace(wt.BranchName))
                {
                    worktreeByBranch.TryAdd(wt.BranchName, wt);
                }
            }

            _allLoadedBranches = localBranches
                .Select(b =>
                {
                    worktreeByBranch.TryGetValue(b.Name, out var checkedOutWt);
                    return new LocalBranchItemViewModel(
                        b,
                        repo.RootPath,
                        checkedOutWt?.WorktreeAlias,
                        checkedOutWt?.Path);
                })
                .ToList();

            UpdateCounters();
            ApplyFilters(prevWorktreePath, prevBranchName, prevCommitKey, prevFilePath, silent);

            LastRefreshedText = DateTime.Now.ToString("HH:mm:ss");
            if (!silent)
            {
                StatusMessage = $"{repo.DisplayName}: {_allLoadedWorktrees.Count} worktree(s), {_allLoadedBranches.Count} local branch(es).";
            }
        }
        catch (OperationCanceledException)
        {
            // Newer refresh superseded this one.
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                ErrorMessage = ex.Message;
                StatusMessage = "Refresh failed";
            }
            else
            {
                StatusMessage = $"Auto-refresh skipped: {ex.Message}";
            }
        }
        finally
        {
            if (!silent)
            {
                IsLoading = false;
            }
        }
    }

    private void ApplyFilters(
        string? preserveWorktreePath = null,
        string? preserveBranchName = null,
        string? preserveCommitKey = null,
        string? preserveFilePath = null,
        bool silent = false)
    {
        var activeWorktreePath = preserveWorktreePath ?? SelectedWorktree?.Path;
        var activeBranchName = preserveBranchName ?? SelectedLocalBranch?.Name;
        var activeCommitKey = preserveCommitKey ?? ActiveSelectedCommit?.Key;
        var activeFile = preserveFilePath ?? SelectedChangedFile?.RelativePath;
        var query = SearchQuery.Trim();

        // Filter worktrees
        IEnumerable<WorktreeItemViewModel> wtSource = _allLoadedWorktrees;
        if (!string.IsNullOrWhiteSpace(query))
        {
            wtSource = wtSource.Where(w =>
                w.SidebarLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                w.Path.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (w.AgentHint?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (w.Model.LastCommitSubject?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var nextWorktrees = wtSource.ToList();

        // Filter local branches
        IEnumerable<LocalBranchItemViewModel> branchSource = _allLoadedBranches;
        if (!string.IsNullOrWhiteSpace(query))
        {
            branchSource = branchSource.Where(b =>
                b.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                b.LastCommitSubject.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                b.ShortSha.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (b.CheckedOutWorktreeAlias?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var nextBranches = branchSource.ToList();

        var worktreesUnchanged = AreWorktreeListsEquivalent(FilteredWorktrees, nextWorktrees);
        var branchesUnchanged = AreBranchListsEquivalent(FilteredLocalBranches, nextBranches);

        if (silent && worktreesUnchanged && branchesUnchanged)
        {
            if (SelectedWorktree is not null && SelectedCommit?.IsUncommitted == true && SelectedChangedFile is not null)
            {
                _ = LoadDiffForSelectedFileAsync(SelectedChangedFile, silent: true);
            }

            return;
        }

        var prevScope = ActiveScopeKey;

        _suppressWorktreeSelectionSideEffects = true;
        _suppressBranchSelectionSideEffects = true;
        try
        {
            if (!worktreesUnchanged)
            {
                FilteredWorktrees.Clear();
                foreach (var item in nextWorktrees)
                {
                    FilteredWorktrees.Add(item);
                }

                OnPropertyChanged(nameof(HasFilteredWorktrees));
            }

            if (!branchesUnchanged)
            {
                FilteredLocalBranches.Clear();
                foreach (var item in nextBranches)
                {
                    FilteredLocalBranches.Add(item);
                }

                OnPropertyChanged(nameof(HasFilteredLocalBranches));
            }

            // Preserve whichever kind was selected (local branch vs worktree).
            if (activeBranchName is not null && activeWorktreePath is null)
            {
                var matchedBranch = FilteredLocalBranches.FirstOrDefault(b =>
                    b.Name.Equals(activeBranchName, StringComparison.Ordinal));
                if (matchedBranch is not null)
                {
                    SelectedWorktree = null;
                    SelectedLocalBranch = matchedBranch;
                }
                else
                {
                    SelectedLocalBranch = null;
                    SelectedWorktree = FilteredWorktrees.FirstOrDefault();
                }
            }
            else
            {
                var matchedWt = activeWorktreePath is not null
                    ? FilteredWorktrees.FirstOrDefault(w => w.Path.Equals(activeWorktreePath, StringComparison.OrdinalIgnoreCase))
                    : null;

                SelectedLocalBranch = null;
                SelectedWorktree = matchedWt ?? FilteredWorktrees.FirstOrDefault();

                if (SelectedWorktree is null && FilteredLocalBranches.Count > 0)
                {
                    SelectedLocalBranch = FilteredLocalBranches[0];
                }
            }
        }
        finally
        {
            _suppressWorktreeSelectionSideEffects = false;
            _suppressBranchSelectionSideEffects = false;
        }

        if (!HasActiveInspector)
        {
            ClearCommitAndDiffState();
            return;
        }

        var isSameScope = string.Equals(prevScope, ActiveScopeKey, StringComparison.OrdinalIgnoreCase);
        _ = LoadCommitsForActiveSelectionAsync(
            silent: silent && isSameScope,
            preserveCommitKey: isSameScope ? activeCommitKey : null,
            preserveFilePath: isSameScope ? activeFile : null);
    }

    private async Task LoadCommitsForActiveSelectionAsync(
        bool silent,
        string? preserveCommitKey = null,
        string? preserveFilePath = null)
    {
        _commitsCts?.Cancel();
        _commitsCts?.Dispose();
        _commitsCts = new CancellationTokenSource();
        var ct = _commitsCts.Token;

        var gitDir = ActiveGitDirectory;
        var worktree = SelectedWorktree;
        var localBranch = SelectedLocalBranch;

        if (string.IsNullOrWhiteSpace(gitDir))
        {
            ClearCommitAndDiffState();
            return;
        }

        if (worktree is { IsBare: true } or { DirectoryExists: false })
        {
            ClearCommitAndDiffState();
            return;
        }

        if (!silent)
        {
            IsCommitsLoading = true;
        }

        try
        {
            var revision = worktree is null ? localBranch?.Name : null;
            var localRefForIncoming = worktree is not null ? "HEAD" : localBranch?.Name;
            var upstreamRef = worktree?.UpstreamBranch ?? localBranch?.UpstreamBranch;
            var behindCount = worktree?.BehindCount ?? localBranch?.BehindCount ?? 0;

            var logTask = _gitService.GetCommitsAsync(gitDir, limit: 80, revision: revision, ct);
            var incomingTask = behindCount > 0 && !string.IsNullOrWhiteSpace(localRefForIncoming) && !string.IsNullOrWhiteSpace(upstreamRef)
                ? _gitService.GetIncomingCommitsAsync(gitDir, localRefForIncoming, upstreamRef, limit: 50, ct)
                : Task.FromResult<IReadOnlyList<CommitEntry>>([]);

            await Task.WhenAll(logTask, incomingTask);
            ct.ThrowIfCancellationRequested();

            var logEntries = logTask.Result;
            var incomingEntries = incomingTask.Result;

            var activeBranchName = worktree is { IsDetached: false, IsBare: false }
                ? worktree.BranchName
                : localBranch?.Name;

            var (nextIncomingCommits, nextCommits) = await Task.Run(() =>
            {
                var incomingGraph = CommitGraphBuilder.Build(incomingEntries);
                var incomingList = new List<CommitItemViewModel>(incomingEntries.Count);
                for (var i = 0; i < incomingEntries.Count; i++)
                {
                    incomingList.Add(new CommitItemViewModel(
                        incomingEntries[i],
                        incomingGraph[i],
                        activeBranchName: activeBranchName,
                        activeUpstreamBranch: upstreamRef));
                }

                var localEntries = new List<CommitEntry>(logEntries.Count + 1);
                if (worktree is { IsDirty: true })
                {
                    localEntries.Add(CommitItemViewModel.CreateUncommittedEntry(worktree));
                }

                localEntries.AddRange(logEntries);

                var localGraph = CommitGraphBuilder.Build(localEntries);
                var localList = new List<CommitItemViewModel>(localEntries.Count);
                var headSha = logEntries.Count > 0 ? logEntries[0].FullSha : null;
                for (var i = 0; i < localEntries.Count; i++)
                {
                    var entry = localEntries[i];
                    var isBranchHead = !entry.IsUncommitted
                        && headSha is not null
                        && string.Equals(entry.FullSha, headSha, StringComparison.Ordinal);
                    localList.Add(new CommitItemViewModel(entry, localGraph[i], isBranchHead, activeBranchName, upstreamRef));
                }

                return ((IReadOnlyList<CommitItemViewModel>)incomingList, (IReadOnlyList<CommitItemViewModel>)localList);
            }, ct);

            ct.ThrowIfCancellationRequested();

            if (silent
                && AreCommitListsEquivalent(IncomingCommits, nextIncomingCommits)
                && AreCommitListsEquivalent(Commits, nextCommits))
            {
                if (ActiveSelectedCommit?.IsUncommitted == true)
                {
                    await LoadFilesForSelectedCommitAsync(ActiveSelectedCommit, silent: true, preserveFilePath: preserveFilePath);
                }

                return;
            }

            var targetKey = preserveCommitKey ?? ActiveSelectedCommit?.Key;
            CommitItemViewModel? nextActiveCommit;

            _suppressCommitSelectionSideEffects = true;
            try
            {
                IncomingCommits = nextIncomingCommits;
                Commits = nextCommits;

                var matchedIncoming = targetKey is not null
                    ? IncomingCommits.FirstOrDefault(c => string.Equals(c.Key, targetKey, StringComparison.OrdinalIgnoreCase))
                    : null;

                if (matchedIncoming is not null)
                {
                    SelectedIncomingCommit = matchedIncoming;
                    SelectedCommit = null;
                    nextActiveCommit = matchedIncoming;
                }
                else
                {
                    var matchedLocal = targetKey is not null
                        ? Commits.FirstOrDefault(c => string.Equals(c.Key, targetKey, StringComparison.OrdinalIgnoreCase))
                        : null;

                    SelectedIncomingCommit = null;
                    SelectedCommit = matchedLocal ?? Commits.FirstOrDefault();
                    nextActiveCommit = SelectedCommit;
                }
            }
            finally
            {
                _suppressCommitSelectionSideEffects = false;
            }

            await LoadFilesForSelectedCommitAsync(
                nextActiveCommit,
                silent: silent && string.Equals(targetKey, nextActiveCommit?.Key, StringComparison.OrdinalIgnoreCase),
                preserveFilePath: preserveFilePath);
        }
        catch (OperationCanceledException)
        {
            // Ignore superseded commits load.
        }
        finally
        {
            if (!silent)
            {
                IsCommitsLoading = false;
            }
        }
    }

    private async Task LoadFilesForSelectedCommitAsync(
        CommitItemViewModel? commit,
        bool silent,
        string? preserveFilePath = null)
    {
        _commitFilesCts?.Cancel();
        _commitFilesCts?.Dispose();
        _commitFilesCts = new CancellationTokenSource();
        var ct = _commitFilesCts.Token;

        var gitDir = ActiveGitDirectory;
        var worktree = SelectedWorktree;
        if (string.IsNullOrWhiteSpace(gitDir) || commit is null)
        {
            ActiveChangedFiles.Clear();
            ActiveChangedFileTree = [];
            SelectedFileTreeNode = null;
            OnPropertyChanged(nameof(HasActiveChangedFiles));
            OnPropertyChanged(nameof(ActiveChangedFilesCount));
            OnPropertyChanged(nameof(ShowEmptyFilesMessage));
            OnPropertyChanged(nameof(ShowFilesLoadingOverlay));
            SelectedChangedFile = null;
            return;
        }

        IReadOnlyList<ChangedFileViewModel> nextFiles;
        var setLoadingFlag = !silent && !commit.IsUncommitted;
        if (setLoadingFlag)
        {
            IsCommitFilesLoading = true;
            _suppressFileSelectionSideEffects = true;
            try
            {
                ActiveChangedFiles.Clear();
                ActiveChangedFileTree = [];
                SelectedFileTreeNode = null;
                SelectedChangedFile = null;
                DiffLines = [];
                _loadedDiffScopeKey = null;
                _loadedDiffCommitKey = null;
                _loadedDiffFilePath = null;
                OnPropertyChanged(nameof(HasActiveChangedFiles));
                OnPropertyChanged(nameof(ActiveChangedFilesCount));
                OnPropertyChanged(nameof(ShowEmptyFilesMessage));
                OnPropertyChanged(nameof(ShowFilesLoadingOverlay));
            }
            finally
            {
                _suppressFileSelectionSideEffects = false;
            }
        }

        ChangedFileViewModel? nextFile;
        try
        {
            if (commit.IsUncommitted)
            {
                nextFiles = worktree?.ChangedFiles ?? [];
            }
            else
            {
                var rawFiles = await _gitService.GetCommitFilesAsync(gitDir, commit.FullSha, ct);
                ct.ThrowIfCancellationRequested();
                nextFiles = await Task.Run(() => rawFiles.Select(f => new ChangedFileViewModel(f)).ToList(), ct);
            }

            var activeFilePath = preserveFilePath ?? SelectedChangedFile?.RelativePath;

            if (silent && AreChangedFileListsEquivalent(ActiveChangedFiles, nextFiles))
            {
                if (commit.IsUncommitted && SelectedChangedFile is not null)
                {
                    await LoadDiffForSelectedFileAsync(SelectedChangedFile, silent: true);
                }

                return;
            }

            var collapsedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ChangedFileTreeNodeViewModel.CollectCollapsedFolders(ActiveChangedFileTree, collapsedFolders);
            var nextTree = await Task.Run(() => ChangedFileTreeNodeViewModel.BuildTree(nextFiles, collapsedFolders), ct);
            ct.ThrowIfCancellationRequested();

            _suppressFileSelectionSideEffects = true;
            try
            {
                ActiveChangedFiles.Clear();
                foreach (var f in nextFiles)
                {
                    ActiveChangedFiles.Add(f);
                }

                ActiveChangedFileTree = nextTree;

                OnPropertyChanged(nameof(HasActiveChangedFiles));
                OnPropertyChanged(nameof(ActiveChangedFilesCount));
                OnPropertyChanged(nameof(ShowEmptyFilesMessage));
                OnPropertyChanged(nameof(ShowFilesLoadingOverlay));

                var nextNode = !string.IsNullOrWhiteSpace(activeFilePath)
                    ? ChangedFileTreeNodeViewModel.FindFileNode(ActiveChangedFileTree, activeFilePath)
                    : null;

                nextNode ??= ChangedFileTreeNodeViewModel.FindFirstFileNode(ActiveChangedFileTree);
                SelectedFileTreeNode = nextNode;

                nextFile = nextNode?.File ?? ActiveChangedFiles.FirstOrDefault();
                SelectedChangedFile = nextFile;
            }
            finally
            {
                _suppressFileSelectionSideEffects = false;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (setLoadingFlag)
            {
                IsCommitFilesLoading = false;
            }
        }

        var isSameLoadedDiff = nextFile is not null
            && string.Equals(_loadedDiffScopeKey, ActiveScopeKey, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_loadedDiffCommitKey, commit.Key, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_loadedDiffFilePath, nextFile.RelativePath, StringComparison.OrdinalIgnoreCase);

        await LoadDiffForSelectedFileAsync(nextFile, silent: silent || isSameLoadedDiff);
    }

    private async Task LoadDiffForSelectedFileAsync(ChangedFileViewModel? file, bool silent = false)
    {
        _diffCts?.Cancel();
        _diffCts?.Dispose();
        _diffCts = new CancellationTokenSource();
        var ct = _diffCts.Token;

        var gitDir = ActiveGitDirectory;
        var scopeKey = ActiveScopeKey;
        var commit = ActiveSelectedCommit;
        if (string.IsNullOrWhiteSpace(gitDir) || commit is null || file is null)
        {
            DiffLines = [];
            _loadedDiffScopeKey = null;
            _loadedDiffCommitKey = null;
            _loadedDiffFilePath = null;
            IsDiffLoading = false;
            return;
        }

        var keepExistingDuringLoad = silent
            && string.Equals(_loadedDiffScopeKey, scopeKey, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_loadedDiffCommitKey, commit.Key, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_loadedDiffFilePath, file.RelativePath, StringComparison.OrdinalIgnoreCase);

        if (!keepExistingDuringLoad)
        {
            DiffLines = [];
            IsDiffLoading = true;
        }

        try
        {
            var lines = commit.IsUncommitted
                ? await _gitService.GetFileDiffAsync(gitDir, file.Model, ct)
                : await _gitService.GetCommitFileDiffAsync(gitDir, commit.FullSha, file.Model, ct);

            ct.ThrowIfCancellationRequested();

            _loadedDiffScopeKey = scopeKey;
            _loadedDiffCommitKey = commit.Key;
            _loadedDiffFilePath = file.RelativePath;

            if (keepExistingDuringLoad && AreDiffLinesEqual(DiffLines, lines))
            {
                return;
            }

            var nextDiff = await Task.Run(() => lines.Select(l => new DiffLineViewModel(l)).ToList(), ct);
            ct.ThrowIfCancellationRequested();
            DiffLines = nextDiff;
        }
        catch (OperationCanceledException)
        {
            // Ignore superseded diff load.
        }
        catch (Exception ex)
        {
            if (!keepExistingDuringLoad)
            {
                DiffLines = [new DiffLineViewModel(new DiffLine(DiffLineKind.Info, $"Error loading diff: {ex.Message}"))];
            }
        }
        finally
        {
            if (!keepExistingDuringLoad)
            {
                IsDiffLoading = false;
            }
        }
    }

    private void ClearCommitAndDiffState()
    {
        _commitsCts?.Cancel();
        _commitFilesCts?.Cancel();
        _diffCts?.Cancel();

        _suppressCommitSelectionSideEffects = true;
        _suppressFileSelectionSideEffects = true;
        try
        {
            IncomingCommits = [];
            SelectedIncomingCommit = null;
            Commits = [];
            SelectedCommit = null;

            ActiveChangedFiles.Clear();
            ActiveChangedFileTree = [];
            SelectedFileTreeNode = null;
            SelectedChangedFile = null;
            OnPropertyChanged(nameof(HasActiveChangedFiles));
            OnPropertyChanged(nameof(ActiveChangedFilesCount));
            OnPropertyChanged(nameof(ShowEmptyFilesMessage));
            OnPropertyChanged(nameof(ShowFilesLoadingOverlay));

            DiffLines = [];
            _loadedDiffScopeKey = null;
            _loadedDiffCommitKey = null;
            _loadedDiffFilePath = null;
        }
        finally
        {
            _suppressCommitSelectionSideEffects = false;
            _suppressFileSelectionSideEffects = false;
        }
    }

    private static bool AreDiffLinesEqual(IReadOnlyList<DiffLineViewModel> current, IReadOnlyList<DiffLine> next)
    {
        if (current.Count != next.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            if (current[i].Model != next[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreChangedFileListsEquivalent(
        IReadOnlyList<ChangedFileViewModel> current,
        IReadOnlyList<ChangedFileViewModel> next)
    {
        if (current.Count != next.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            if (current[i].Model != next[i].Model)
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreCommitListsEquivalent(
        IReadOnlyList<CommitItemViewModel> current,
        IReadOnlyList<CommitItemViewModel> next)
    {
        if (current.Count != next.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            if (!string.Equals(a.Key, b.Key, StringComparison.Ordinal)
                || !string.Equals(a.Subject, b.Subject, StringComparison.Ordinal)
                || !string.Equals(a.Author, b.Author, StringComparison.Ordinal)
                || !string.Equals(a.DateText, b.DateText, StringComparison.Ordinal)
                || a.Decorations.Count != b.Decorations.Count)
            {
                return false;
            }

            for (var d = 0; d < a.Decorations.Count; d++)
            {
                if (a.Decorations[d].Model != b.Decorations[d].Model)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool AreBranchListsEquivalent(
        IReadOnlyList<LocalBranchItemViewModel> current,
        IReadOnlyList<LocalBranchItemViewModel> next)
    {
        if (current.Count != next.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            if (a.Model != b.Model
                || !string.Equals(a.CheckedOutWorktreeAlias, b.CheckedOutWorktreeAlias, StringComparison.Ordinal)
                || !string.Equals(a.ActivityText, b.ActivityText, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreWorktreeListsEquivalent(
        IReadOnlyList<WorktreeItemViewModel> current,
        IReadOnlyList<WorktreeItemViewModel> next)
    {
        if (current.Count != next.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            if (!string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(a.BranchName, b.BranchName, StringComparison.Ordinal)
                || !string.Equals(a.ShortSha, b.ShortSha, StringComparison.Ordinal)
                || a.IsLocked != b.IsLocked
                || a.IsPrunable != b.IsPrunable
                || a.IsDetached != b.IsDetached
                || a.DirectoryExists != b.DirectoryExists
                || a.Model.AheadCount != b.Model.AheadCount
                || a.Model.BehindCount != b.Model.BehindCount
                || !string.Equals(a.Model.LastCommitSubject, b.Model.LastCommitSubject, StringComparison.Ordinal)
                || !string.Equals(a.ActivityText, b.ActivityText, StringComparison.Ordinal)
                || a.Model.ChangedFiles.Count != b.Model.ChangedFiles.Count)
            {
                return false;
            }

            for (var f = 0; f < a.Model.ChangedFiles.Count; f++)
            {
                if (a.Model.ChangedFiles[f] != b.Model.ChangedFiles[f])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private void UpdateCounters()
    {
        TotalWorktreesCount = _allLoadedWorktrees.Count;
        LinkedWorktreesCount = _allLoadedWorktrees.Count(w => w.IsLinked);
        DirtyWorktreesCount = _allLoadedWorktrees.Count(w => w.IsDirty || w.HasConflicts);
        AgentWorktreesCount = _allLoadedWorktrees.Count(w => w.HasAgentHint);
        TotalLocalBranchesCount = _allLoadedBranches.Count;
    }

    private void ApplyTheme()
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = IsDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    private void SaveState()
    {
        var state = new PersistedAppState(
            Repositories: Repositories.Select(r => r.Entry).ToList(),
            LastSelectedRepositoryPath: SelectedRepository?.RootPath,
            AutoRefreshEnabled: AutoRefreshEnabled,
            IsDarkTheme: IsDarkTheme);

        _store.Save(state);
    }

    public void Dispose()
    {
        _autoRefreshTimer.Stop();
        _autoFetchTimer.Stop();
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _commitsCts?.Cancel();
        _commitsCts?.Dispose();
        _commitFilesCts?.Cancel();
        _commitFilesCts?.Dispose();
        _diffCts?.Cancel();
        _diffCts?.Dispose();
    }
}
