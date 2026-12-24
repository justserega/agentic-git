using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using Agit.Models;
using Agit.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Velopack;

namespace Agit.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly GitWorktreeService _gitService;
    private readonly RepositoryStore _store;
    private readonly ShellLauncher _shell;
    private readonly AppUpdateService _updateService;
    private readonly DispatcherTimer _autoRefreshTimer;
    private readonly DispatcherTimer _autoFetchTimer;
    private readonly DispatcherTimer _updateCheckTimer;
    private readonly HashSet<string> _initialFetchedRepos = new(StringComparer.OrdinalIgnoreCase);

    private const int DefaultCommitLoadLimit = 80;
    private const int CommitSearchLimit = 200;
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromMinutes(20);

    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _commitsCts;
    private CancellationTokenSource? _commitSearchCts;
    private CancellationTokenSource? _commitFilesCts;
    private CancellationTokenSource? _diffCts;
    private CancellationTokenSource? _updateCts;
    private UpdateInfo? _availableUpdate;
    private bool _isCheckingForUpdates;
    private bool _disposed;
    private List<WorktreeItemViewModel> _allLoadedWorktrees = [];
    private List<LocalBranchItemViewModel> _allLoadedBranches = [];
    private List<RemoteBranchItemViewModel> _allLoadedRemoteBranches = [];
    private IReadOnlyList<CommitItemViewModel> _allLoadedCommits = [];
    private IReadOnlyList<CommitItemViewModel> _allLoadedIncomingCommits = [];
    private HashSet<string> _loadedOutgoingShas = new(StringComparer.Ordinal);
    private string? _loadedBranchHeadSha;
    private string? _loadedActiveBranchName;
    private string? _loadedActiveUpstreamBranch;
    private HashSet<string> _loadedLocalBranchNames = new(StringComparer.Ordinal);
    private HashSet<string> _loadedTrackedUpstreamBranches = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedBranchFolders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedRemoteBranchFolders = new(StringComparer.Ordinal);
    private bool _branchTreeWasSearchExpanded;
    private bool _remoteBranchTreeWasSearchExpanded;
    private bool _suppressSelectionReload;
    private bool _suppressWorktreeSelectionSideEffects;
    private bool _suppressBranchSelectionSideEffects;
    private bool _suppressRemoteBranchSelectionSideEffects;
    private bool _suppressCommitSelectionSideEffects;
    private bool _suppressFileSelectionSideEffects;
    private string? _loadedDiffScopeKey;
    private string? _loadedDiffCommitKey;
    private string? _loadedDiffFilePath;
    private int _openModalCount;
    private bool _pullUseRebase;
    private bool _pullUpdateSubmodules;

    public Func<Task<string?>>? PickFolderAsync { get; set; }
    public Func<string, Task>? CopyToClipboardAsync { get; set; }
    public Func<CreateWorktreeViewModel, Task<string?>>? ShowCreateWorktreeDialogAsync { get; set; }
    public Func<CommitDetailsViewModel, Task>? ShowCommitDetailsDialogAsync { get; set; }
    public Func<ConfirmActionViewModel, Task<bool>>? ShowConfirmDialogAsync { get; set; }
    public Func<SettingsViewModel, Task>? ShowSettingsDialogAsync { get; set; }
    public Action? RequestFocusCommitSearch { get; set; }
    public Action? RequestScrollSelectedCommitIntoView { get; set; }

    public ObservableCollection<RepositoryItemViewModel> Repositories { get; } = [];
    public ObservableCollection<WorktreeItemViewModel> FilteredWorktrees { get; } = [];
    public ObservableCollection<LocalBranchItemViewModel> FilteredLocalBranches { get; } = [];
    public ObservableCollection<RemoteBranchItemViewModel> FilteredRemoteBranches { get; } = [];
    public ObservableCollection<ChangedFileViewModel> ActiveChangedFiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIncomingCommits))]
    [NotifyPropertyChangedFor(nameof(UpcomingSectionTitle))]
    [NotifyPropertyChangedFor(nameof(CommitSearchSummaryText))]
    [NotifyPropertyChangedFor(nameof(EmptyCommitsMessage))]
    [NotifyPropertyChangedFor(nameof(ShowClearCommitSearchInEmptyState))]
    private IReadOnlyList<CommitItemViewModel> _incomingCommits = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommits))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyCommitsMessage))]
    [NotifyPropertyChangedFor(nameof(ShowClearCommitSearchInEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowCommitsLoadingOverlay))]
    [NotifyPropertyChangedFor(nameof(CommitSearchSummaryText))]
    [NotifyPropertyChangedFor(nameof(OutgoingCommitsCount))]
    [NotifyPropertyChangedFor(nameof(HasOutgoingCommits))]
    [NotifyPropertyChangedFor(nameof(OutgoingCommitsBadgeText))]
    [NotifyPropertyChangedFor(nameof(SelectedWorktreePushLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedLocalBranchPushLabel))]
    [NotifyPropertyChangedFor(nameof(HighlightPushButton))]
    private IReadOnlyList<CommitItemViewModel> _commits = [];

    [ObservableProperty]
    private IReadOnlyList<LocalBranchTreeNodeViewModel> _localBranchTree = [];

    [ObservableProperty]
    private LocalBranchTreeNodeViewModel? _selectedLocalBranchTreeNode;

    [ObservableProperty]
    private IReadOnlyList<RemoteBranchTreeNodeViewModel> _remoteBranchTree = [];

    [ObservableProperty]
    private RemoteBranchTreeNodeViewModel? _selectedRemoteBranchTreeNode;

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
    [NotifyPropertyChangedFor(nameof(HasSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(HasSelectedRemoteBranch))]
    [NotifyPropertyChangedFor(nameof(HasActiveInspector))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitsBranchLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveIncoming))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingLabel))]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(SelectedWorktreePullLabel))]
    [NotifyPropertyChangedFor(nameof(CanPushSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(SelectedWorktreePushLabel))]
    [NotifyPropertyChangedFor(nameof(HighlightPushButton))]
    [NotifyPropertyChangedFor(nameof(SelectedWorktreeHasSubmodules))]
    [NotifyPropertyChangedFor(nameof(CanUpdateSelectedWorktreeSubmodules))]
    [NotifyPropertyChangedFor(nameof(SelectedWorktreeSubmodulesLabel))]
    private WorktreeItemViewModel? _selectedWorktree;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(HasSelectedRemoteBranch))]
    [NotifyPropertyChangedFor(nameof(HasActiveInspector))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitsBranchLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveIncoming))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingLabel))]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(SelectedLocalBranchPullLabel))]
    [NotifyPropertyChangedFor(nameof(CanPushSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(SelectedLocalBranchPushLabel))]
    [NotifyPropertyChangedFor(nameof(HighlightPushButton))]
    private LocalBranchItemViewModel? _selectedLocalBranch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedRemoteBranch))]
    [NotifyPropertyChangedFor(nameof(HasActiveInspector))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitsBranchLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveIncoming))]
    [NotifyPropertyChangedFor(nameof(ActiveIncomingLabel))]
    private RemoteBranchItemViewModel? _selectedRemoteBranch;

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
    [NotifyPropertyChangedFor(nameof(IsActiveCommitBodyLong))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitBodyDisplay))]
    [NotifyPropertyChangedFor(nameof(CommitBodyToggleLabel))]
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
    [NotifyPropertyChangedFor(nameof(IsActiveCommitBodyLong))]
    [NotifyPropertyChangedFor(nameof(ActiveCommitBodyDisplay))]
    [NotifyPropertyChangedFor(nameof(CommitBodyToggleLabel))]
    private CommitItemViewModel? _selectedCommit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveCommitShaButtonText))]
    private bool _isShaCopiedFeedback;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveCommitBodyDisplay))]
    [NotifyPropertyChangedFor(nameof(CommitBodyToggleLabel))]
    private bool _isCommitBodyExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFile))]
    private ChangedFileViewModel? _selectedChangedFile;

    [ObservableProperty]
    private ChangedFileTreeNodeViewModel? _selectedFileTreeNode;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCommitSearchActive))]
    [NotifyPropertyChangedFor(nameof(UpcomingSectionTitle))]
    [NotifyPropertyChangedFor(nameof(ShowCommitSearchSummary))]
    [NotifyPropertyChangedFor(nameof(CommitSearchSummaryText))]
    [NotifyPropertyChangedFor(nameof(EmptyCommitsMessage))]
    [NotifyPropertyChangedFor(nameof(ShowClearCommitSearchInEmptyState))]
    private string _commitSearchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyCommitsMessage))]
    [NotifyPropertyChangedFor(nameof(ShowClearCommitSearchInEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowCommitsLoadingOverlay))]
    [NotifyPropertyChangedFor(nameof(ShowCommitSearchSummary))]
    [NotifyPropertyChangedFor(nameof(IsCommitsOrSearchLoading))]
    [NotifyPropertyChangedFor(nameof(CommitsLoadingText))]
    [NotifyPropertyChangedFor(nameof(CommitsOverlayText))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isCommitSearching;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommitSearchSummaryText))]
    private bool _commitSearchReachedLimit;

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
    [NotifyPropertyChangedFor(nameof(CanPushSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(CanPushSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(CanUpdateSelectedWorktreeSubmodules))]
    [NotifyPropertyChangedFor(nameof(IsGlobalBusy))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isPulling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPushSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(CanPushSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(SelectedWorktreePushLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedLocalBranchPushLabel))]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(CanUpdateSelectedWorktreeSubmodules))]
    [NotifyPropertyChangedFor(nameof(IsGlobalBusy))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isPushing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(CanPullSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(CanPushSelectedWorktree))]
    [NotifyPropertyChangedFor(nameof(CanPushSelectedLocalBranch))]
    [NotifyPropertyChangedFor(nameof(CanUpdateSelectedWorktreeSubmodules))]
    [NotifyPropertyChangedFor(nameof(SelectedWorktreeSubmodulesLabel))]
    [NotifyPropertyChangedFor(nameof(IsGlobalBusy))]
    [NotifyPropertyChangedFor(nameof(IsAnyBusy))]
    private bool _isUpdatingSubmodules;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyCommitsMessage))]
    [NotifyPropertyChangedFor(nameof(ShowClearCommitSearchInEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowCommitsLoadingOverlay))]
    [NotifyPropertyChangedFor(nameof(ShowCommitSearchSummary))]
    [NotifyPropertyChangedFor(nameof(IsCommitsOrSearchLoading))]
    [NotifyPropertyChangedFor(nameof(CommitsLoadingText))]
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
    private int _totalRemoteBranchesCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdate))]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyPropertyChangedFor(nameof(UpdateButtonLabel))]
    [NotifyPropertyChangedFor(nameof(UpdateButtonToolTip))]
    private string? _availableUpdateVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyPropertyChangedFor(nameof(UpdateButtonLabel))]
    private bool _isDownloadingUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateButtonLabel))]
    private int _updateDownloadProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateButtonLabel))]
    [NotifyPropertyChangedFor(nameof(UpdateButtonToolTip))]
    private bool _isUpdateReadyToRestart;

    public bool HasAvailableUpdate => !string.IsNullOrWhiteSpace(AvailableUpdateVersion);
    public bool CanInstallUpdate => HasAvailableUpdate && !IsDownloadingUpdate;
    public string UpdateButtonLabel => IsDownloadingUpdate
        ? $"Updating {UpdateDownloadProgress}%..."
        : IsUpdateReadyToRestart
            ? $"Restart v{AvailableUpdateVersion}"
            : $"Update v{AvailableUpdateVersion}";
    public string UpdateButtonToolTip => IsUpdateReadyToRestart
        ? $"Restart Agit to apply v{AvailableUpdateVersion}"
        : $"Download and install Agit v{AvailableUpdateVersion} (current: v{_updateService.CurrentVersion})";

    public IReadOnlyList<WorktreeItemViewModel> AllWorktrees => _allLoadedWorktrees;
    public bool HasRepositories => Repositories.Count > 0;
    public bool HasSelectedWorktree => SelectedWorktree is not null;
    public bool HasSelectedLocalBranch => SelectedLocalBranch is not null && SelectedWorktree is null;
    public bool HasSelectedRemoteBranch => SelectedRemoteBranch is not null && SelectedWorktree is null && SelectedLocalBranch is null;
    public bool HasActiveInspector => SelectedWorktree is not null || SelectedLocalBranch is not null || SelectedRemoteBranch is not null;
    public bool HasActiveChangedFiles => ActiveChangedFiles.Count > 0;
    public int ActiveChangedFilesCount => ActiveChangedFiles.Count;
    public bool HasIncomingCommits => IncomingCommits.Count > 0;
    public string UpcomingSectionTitle => IsCommitSearchActive
        ? $"↓ UPCOMING ({IncomingCommits.Count} matching)"
        : $"↓ UPCOMING ({IncomingCommits.Count})";
    public bool HasCommits => Commits.Count > 0;
    public bool IsCommitSearchActive => !string.IsNullOrWhiteSpace(CommitSearchQuery);
    public bool IsCommitsOrSearchLoading => IsCommitsLoading || IsCommitSearching;
    public string CommitsLoadingText => IsCommitSearching ? "Searching..." : "Loading...";
    public string CommitsOverlayText => IsCommitSearching ? "Searching commits..." : "Loading commits...";
    public bool ShowCommitSearchSummary => IsCommitSearchActive
        && !IsCommitsLoading
        && !IsCommitSearching
        && !CommitSearchHelper.Parse(CommitSearchQuery).IsEmpty;
    public string CommitSearchSummaryText
    {
        get
        {
            var total = Commits.Count + IncomingCommits.Count;
            if (CommitSearchReachedLimit)
            {
                return $"{total}+ found";
            }

            return total == 1 ? "1 found" : $"{total} found";
        }
    }
    public string EmptyCommitsMessage => IsCommitSearchActive
        ? HasIncomingCommits
            ? "No local commits match (found in Upcoming above)."
            : $"No commits matching \"{CommitSearchQuery.Trim()}\" in this branch."
        : "No commits yet on this branch.";
    public bool ShowClearCommitSearchInEmptyState => ShowEmptyCommitsMessage && IsCommitSearchActive && !HasIncomingCommits;
    public int OutgoingCommitsCount => _allLoadedCommits.Count(c => c.IsOutgoing);
    public bool HasOutgoingCommits => OutgoingCommitsCount > 0;
    public string OutgoingCommitsBadgeText => $"↑{OutgoingCommitsCount} outgoing";
    private CommitItemViewModel? ActiveSelectedCommit => SelectedIncomingCommit ?? SelectedCommit;
    public bool HasDiffLines => DiffLines.Count > 0;
    public bool IsGlobalBusy => IsLoading || IsFetching || IsPulling || IsPushing || IsUpdatingSubmodules;
    public bool IsAnyBusy => IsGlobalBusy || IsCommitsLoading || IsCommitSearching || IsCommitFilesLoading || IsDiffLoading;
    public bool ShowEmptyCommitsMessage => !HasCommits && !IsCommitsLoading && !IsCommitSearching;
    public bool ShowCommitsLoadingOverlay => (IsCommitsLoading || IsCommitSearching) && !HasCommits;
    public bool ShowEmptyFilesMessage => !HasActiveChangedFiles && !IsCommitFilesLoading && !IsCommitsLoading;
    public bool ShowFilesLoadingOverlay => (IsCommitFilesLoading || IsCommitsLoading) && !HasActiveChangedFiles;
    public bool ShowDiffLoadingOverlay => IsDiffLoading && !HasDiffLines;
    public string SelectedWorktreePullLabel => IsPulling ? "Pulling..." : SelectedWorktree?.PullButtonLabel ?? "Pull";
    public string SelectedLocalBranchPullLabel => IsPulling ? "Pulling..." : SelectedLocalBranch?.PullButtonLabel ?? "Pull";
    public string SelectedWorktreePushLabel => IsPushing
        ? "Pushing..."
        : Math.Max(SelectedWorktree?.AheadCount ?? 0, OutgoingCommitsCount) is > 0 and var count
            ? $"Push (↑{count})"
            : "Push";
    public string SelectedLocalBranchPushLabel => IsPushing
        ? "Pushing..."
        : Math.Max(SelectedLocalBranch?.AheadCount ?? 0, OutgoingCommitsCount) is > 0 and var count
            ? $"Push (↑{count})"
            : "Push";
    public bool HighlightPushButton => (SelectedWorktree?.HasAhead ?? SelectedLocalBranch?.HasAhead ?? false) || HasOutgoingCommits;
    public bool HasSelectedFile => SelectedChangedFile is not null;
    public bool CanCreateWorktree => SelectedRepository is not null;
    public bool HasFilteredWorktrees => FilteredWorktrees.Count > 0;
    public bool HasFilteredLocalBranches => FilteredLocalBranches.Count > 0;
    public bool HasFilteredRemoteBranches => FilteredRemoteBranches.Count > 0;

    public string ActiveCommitsBranchLabel => SelectedWorktree?.BranchName
        ?? SelectedLocalBranch?.Name
        ?? SelectedRemoteBranch?.FullName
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

    public bool IsActiveCommitBodyLong => IsLongCommitBody(ActiveCommitBody);

    public string ActiveCommitBodyDisplay => IsCommitBodyExpanded || !IsActiveCommitBodyLong
        ? ActiveCommitBody
        : TruncateCommitBody(ActiveCommitBody);

    public string CommitBodyToggleLabel => IsCommitBodyExpanded ? "less" : "more";

    public int ActiveIncomingCount => SelectedWorktree?.BehindCount ?? SelectedLocalBranch?.BehindCount ?? 0;
    public bool HasActiveIncoming => ActiveIncomingCount > 0;
    public string ActiveIncomingLabel => $"↓{ActiveIncomingCount} incoming";
    public string FetchButtonLabel => IsFetching ? "Fetching..." : "Fetch";
    public bool CanPullSelectedWorktree => !IsPulling && !IsPushing && !IsUpdatingSubmodules && SelectedWorktree is { CanPull: true };
    public bool CanPullSelectedLocalBranch => !IsPulling && !IsPushing && !IsUpdatingSubmodules && SelectedLocalBranch is { CanPull: true };
    public bool CanPushSelectedWorktree => !IsPushing && !IsPulling && !IsUpdatingSubmodules && SelectedWorktree is { CanPush: true };
    public bool CanPushSelectedLocalBranch => !IsPushing && !IsPulling && !IsUpdatingSubmodules && SelectedLocalBranch is { CanPush: true };
    public bool SelectedWorktreeHasSubmodules => SelectedWorktree is { IsBare: false, DirectoryExists: true } wt
        && GitWorktreeService.HasSubmodules(wt.Path);
    public bool CanUpdateSelectedWorktreeSubmodules => !IsPulling && !IsPushing && !IsUpdatingSubmodules && SelectedWorktreeHasSubmodules;
    public string SelectedWorktreeSubmodulesLabel => IsUpdatingSubmodules ? "Submodules..." : "Submodules";

    public string EmptyFilesMessage => ActiveSelectedCommit?.IsUncommitted == true
        ? "Working tree is clean."
        : "No changed files in this commit.";

    public string ThemeToggleLabel => IsDarkTheme ? "Light" : "Dark";

    private string? ActiveGitDirectory => SelectedWorktree?.Path ?? SelectedRepository?.RootPath;
    private string? ActiveScopeKey => SelectedWorktree is not null
        ? $"wt:{SelectedWorktree.Path}"
        : SelectedLocalBranch is not null
            ? $"branch:{SelectedRepository?.RootPath}|{SelectedLocalBranch.Name}"
            : SelectedRemoteBranch is not null
                ? $"remote:{SelectedRepository?.RootPath}|{SelectedRemoteBranch.FullName}"
                : null;

    public MainWindowViewModel()
        : this(new GitWorktreeService(), new RepositoryStore(), new ShellLauncher(), new AppUpdateService())
    {
    }

    public MainWindowViewModel(
        GitWorktreeService gitService,
        RepositoryStore store,
        ShellLauncher shell,
        AppUpdateService? updateService = null)
    {
        _gitService = gitService;
        _store = store;
        _shell = shell;
        _updateService = updateService ?? new AppUpdateService();

        _autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _autoRefreshTimer.Tick += async (_, _) =>
        {
            if (AutoRefreshEnabled && !IsLoading && !IsFetching && !IsPulling && !IsPushing && !IsUpdatingSubmodules && _openModalCount == 0 && SelectedRepository is not null)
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
            if (AutoRefreshEnabled && !IsFetching && !IsPulling && !IsPushing && !IsUpdatingSubmodules && SelectedRepository is not null)
            {
                await FetchRepositoryInternalAsync(SelectedRepository, silent: true);
            }
        };

        _updateCheckTimer = new DispatcherTimer
        {
            Interval = UpdateCheckInterval
        };
        _updateCheckTimer.Tick += async (_, _) =>
        {
            await CheckForUpdatesInBackgroundAsync(initialDelay: false);
        };
    }

    public async Task InitializeAsync()
    {
        var state = _store.Load();
        AutoRefreshEnabled = state.AutoRefreshEnabled;
        IsDarkTheme = state.IsDarkTheme;
        _pullUseRebase = state.PullUseRebase;
        _pullUpdateSubmodules = state.PullUpdateSubmodules;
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

        if (_updateService.IsInstalled)
        {
            _updateCheckTimer.Start();
            _ = CheckForUpdatesInBackgroundAsync(initialDelay: true);
        }
    }

    private async Task CheckForUpdatesInBackgroundAsync(bool initialDelay = false)
    {
        if (_disposed
            || !_updateService.IsInstalled
            || _isCheckingForUpdates
            || IsDownloadingUpdate
            || IsUpdateReadyToRestart)
        {
            return;
        }

        _isCheckingForUpdates = true;
        try
        {
            if (initialDelay)
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                if (_disposed || IsDownloadingUpdate || IsUpdateReadyToRestart)
                {
                    return;
                }
            }

            var update = await _updateService.CheckForUpdatesAsync();
            if (_disposed || update is null || IsDownloadingUpdate || IsUpdateReadyToRestart)
            {
                return;
            }

            _availableUpdate = update;
            AvailableUpdateVersion = update.TargetFullRelease.Version.ToString();
        }
        catch
        {
            // Silently ignore background update check failures (e.g. offline or rate-limited).
        }
        finally
        {
            _isCheckingForUpdates = false;
        }
    }

    [RelayCommand]
    private async Task InstallAvailableUpdateAsync()
    {
        var update = _availableUpdate;
        if (update is null || IsDownloadingUpdate)
        {
            return;
        }

        if (IsUpdateReadyToRestart)
        {
            _updateService.ApplyUpdatesAndRestart(update);
            return;
        }

        CancelAndDispose(ref _updateCts);
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;

        IsDownloadingUpdate = true;
        UpdateDownloadProgress = 0;
        StatusMessage = $"Downloading Agit v{AvailableUpdateVersion}...";

        try
        {
            await _updateService.DownloadUpdatesAsync(
                update,
                progress => Dispatcher.UIThread.Post(() => UpdateDownloadProgress = progress),
                ct);

            if (_disposed)
            {
                return;
            }

            IsUpdateReadyToRestart = true;
            IsDownloadingUpdate = false;
            StatusMessage = $"Agit v{AvailableUpdateVersion} is ready to install.";

            var confirmVm = new ConfirmActionViewModel(
                title: "Update Ready",
                message: $"Agit v{AvailableUpdateVersion} has been downloaded.",
                detail: $"Current version: v{_updateService.CurrentVersion}\nNew version:     v{AvailableUpdateVersion}\n\nRestart Agit now to apply the update?",
                detailIsMonospace: true,
                confirmButtonText: "Restart & Update",
                showCancelButton: true);

            if (await RunConfirmDialogAsync(confirmVm))
            {
                _updateService.ApplyUpdatesAndRestart(update);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = "Update download failed";
            await ShowErrorModalAsync(
                "Update Failed",
                $"Could not download Agit v{AvailableUpdateVersion}.",
                ex.Message);
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    partial void OnSelectedRepositoryChanged(RepositoryItemViewModel? value)
    {
        foreach (var repo in Repositories)
        {
            repo.IsSelected = ReferenceEquals(repo, value);
        }

        _collapsedBranchFolders.Clear();
        _collapsedRemoteBranchFolders.Clear();
        _branchTreeWasSearchExpanded = false;
        _remoteBranchTreeWasSearchExpanded = false;
        CommitSearchQuery = string.Empty;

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

    partial void OnCommitSearchQueryChanged(string value)
    {
        CancelAndDispose(ref _commitSearchCts);
        CommitSearchReachedLimit = false;

        if (!HasActiveInspector)
        {
            IsCommitSearching = false;
            return;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            IsCommitSearching = false;
            RestoreUnfilteredCommits(scrollIntoView: true);
            return;
        }

        var parsed = CommitSearchHelper.Parse(value);
        if (parsed.IsEmpty)
        {
            IsCommitSearching = false;
            RestoreUnfilteredCommits(scrollIntoView: false);
            return;
        }

        // Instant in-memory filter for zero-latency feedback on loaded commits.
        if (!parsed.HasFileFilters)
        {
            ApplyInMemoryCommitSearch(parsed);
        }

        // Debounced deep Git search across the entire branch history.
        _ = RunDeepCommitSearchAsync(value, debounceMs: 200);
    }

    [RelayCommand]
    private void FocusCommitSearch()
    {
        if (HasActiveInspector)
        {
            RequestFocusCommitSearch?.Invoke();
        }
    }

    [RelayCommand]
    private void ClearCommitSearch()
    {
        if (!string.IsNullOrEmpty(CommitSearchQuery))
        {
            CommitSearchQuery = string.Empty;
        }
    }

    public void ExecuteCommitSearchImmediately()
    {
        if (!HasActiveInspector || string.IsNullOrWhiteSpace(CommitSearchQuery))
        {
            return;
        }

        var parsed = CommitSearchHelper.Parse(CommitSearchQuery);
        if (parsed.IsEmpty)
        {
            return;
        }

        CancelAndDispose(ref _commitSearchCts);
        _ = RunDeepCommitSearchAsync(CommitSearchQuery, debounceMs: 0);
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
            _suppressRemoteBranchSelectionSideEffects = true;
            try
            {
                SelectedLocalBranch = null;
                SelectedLocalBranchTreeNode = null;
                SelectedRemoteBranch = null;
                SelectedRemoteBranchTreeNode = null;
            }
            finally
            {
                _suppressBranchSelectionSideEffects = false;
                _suppressRemoteBranchSelectionSideEffects = false;
            }

            IsCommitsLoading = true;
            ClearCommitAndDiffState();
            _ = LoadCommitsForActiveSelectionAsync(silent: false);
        }
        else if (SelectedLocalBranch is null && SelectedRemoteBranch is null)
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
            _suppressRemoteBranchSelectionSideEffects = true;
            try
            {
                SelectedWorktree = null;
                SelectedRemoteBranch = null;
                SelectedRemoteBranchTreeNode = null;
            }
            finally
            {
                _suppressWorktreeSelectionSideEffects = false;
                _suppressRemoteBranchSelectionSideEffects = false;
            }

            IsCommitsLoading = true;
            ClearCommitAndDiffState();
            _ = LoadCommitsForActiveSelectionAsync(silent: false);
        }
        else if (SelectedWorktree is null && SelectedRemoteBranch is null)
        {
            ClearCommitAndDiffState();
        }
    }

    partial void OnSelectedLocalBranchTreeNodeChanged(LocalBranchTreeNodeViewModel? value)
    {
        if (_suppressBranchSelectionSideEffects)
        {
            return;
        }

        if (value?.Branch is not null)
        {
            SelectedLocalBranch = value.Branch;
        }
    }

    partial void OnSelectedRemoteBranchChanged(RemoteBranchItemViewModel? value)
    {
        if (_suppressRemoteBranchSelectionSideEffects)
        {
            return;
        }

        if (value is not null)
        {
            _suppressWorktreeSelectionSideEffects = true;
            _suppressBranchSelectionSideEffects = true;
            try
            {
                SelectedWorktree = null;
                SelectedLocalBranch = null;
                SelectedLocalBranchTreeNode = null;
            }
            finally
            {
                _suppressWorktreeSelectionSideEffects = false;
                _suppressBranchSelectionSideEffects = false;
            }

            IsCommitsLoading = true;
            ClearCommitAndDiffState();
            _ = LoadCommitsForActiveSelectionAsync(silent: false);
        }
        else if (SelectedWorktree is null && SelectedLocalBranch is null)
        {
            ClearCommitAndDiffState();
        }
    }

    partial void OnSelectedRemoteBranchTreeNodeChanged(RemoteBranchTreeNodeViewModel? value)
    {
        if (_suppressRemoteBranchSelectionSideEffects)
        {
            return;
        }

        if (value?.Branch is not null)
        {
            SelectedRemoteBranch = value.Branch;
        }
    }

    partial void OnSelectedIncomingCommitChanged(CommitItemViewModel? value)
    {
        if (_suppressCommitSelectionSideEffects)
        {
            return;
        }

        IsCommitBodyExpanded = false;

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

        IsCommitBodyExpanded = false;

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
    private async Task OpenRemoteBranchAsWorktreeAsync(RemoteBranchItemViewModel? remoteBranch)
    {
        var targetBranch = remoteBranch ?? SelectedRemoteBranch;
        var targetRepo = SelectedRepository;
        if (targetBranch is null || targetRepo is null || !targetBranch.CanOpenAsWorktree)
        {
            return;
        }

        var branches = await _gitService.GetBranchesAsync(targetRepo.RootPath);
        if (targetBranch.HasLocalBranch && !string.IsNullOrWhiteSpace(targetBranch.LocalBranchName))
        {
            CreateWorktree.InitializeForExistingBranch(_gitService, targetRepo.RootPath, targetBranch.LocalBranchName, branches);
        }
        else
        {
            CreateWorktree.InitializeForRemoteBranch(
                _gitService,
                targetRepo.RootPath,
                targetBranch.FullName,
                targetBranch.ShortBranchName,
                branches);
        }

        await RunCreateWorktreeModalAsync();
    }

    [RelayCommand]
    private void JumpToRemoteBranchWorktree(RemoteBranchItemViewModel? remoteBranch)
    {
        var targetBranch = remoteBranch ?? SelectedRemoteBranch;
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
    private async Task ShowActiveRefInfoAsync()
    {
        if (ShowConfirmDialogAsync is null)
        {
            return;
        }

        if (SelectedWorktree is { } wt)
        {
            var lines = new List<string>
            {
                $"Worktree: {wt.WorktreeAlias}",
                $"Branch:   {(wt.IsDetached ? $"(detached at {wt.ShortSha})" : wt.BranchName)}",
                $"Path:     {wt.Path}",
                $"Upstream: {(wt.HasUpstream ? wt.UpstreamBranch : "(none)")}",
                $"Sync:     {(wt.HasAheadBehind ? wt.AheadBehindText : "Up to date")}",
                $"Status:   {wt.ChangesBreakdown}"
            };

            if (wt.IsLocked)
            {
                var reason = string.IsNullOrWhiteSpace(wt.LockReason) ? string.Empty : $" ({wt.LockReason})";
                lines.Add($"Locked:   Yes{reason}");
            }

            if (wt.HasAgentHint)
            {
                lines.Add($"Agent:    {wt.AgentHint}");
            }

            var vm = new ConfirmActionViewModel(
                title: "Worktree Info",
                message: wt.SidebarLabel,
                detail: string.Join(Environment.NewLine, lines),
                detailIsMonospace: true,
                confirmButtonText: "Close",
                showCancelButton: false);

            await ShowConfirmDialogAsync(vm);
            return;
        }

        if (SelectedLocalBranch is { } branch)
        {
            var upstreamText = branch.HasUpstream
                ? (branch.IsUpstreamGone ? $"{branch.UpstreamBranch} (gone)" : branch.UpstreamBranch!)
                : "(none)";

            var lines = new List<string>
            {
                $"Branch:   {branch.Name}",
                $"Upstream: {upstreamText}",
                $"Sync:     {(branch.HasAheadBehind ? branch.AheadBehindText : "Up to date")}",
                $"Head:     {branch.ShortSha}"
            };

            if (branch.IsCheckedOutInWorktree)
            {
                lines.Add($"Worktree: {branch.CheckedOutWorktreeAlias} ({branch.CheckedOutWorktreePath})");
            }

            if (!string.IsNullOrWhiteSpace(branch.LastCommitSubject))
            {
                lines.Add($"Commit:   {branch.LastCommitSubject}");
            }

            if (!string.IsNullOrWhiteSpace(branch.LastCommitAuthor))
            {
                lines.Add($"Author:   {branch.LastCommitAuthor} ({branch.ActivityText})");
            }

            var vm = new ConfirmActionViewModel(
                title: "Branch Info",
                message: branch.Name,
                detail: string.Join(Environment.NewLine, lines),
                detailIsMonospace: true,
                confirmButtonText: "Close",
                showCancelButton: false);

            await ShowConfirmDialogAsync(vm);
            return;
        }

        if (SelectedRemoteBranch is { } remoteBranch)
        {
            var lines = new List<string>
            {
                $"Remote:   {remoteBranch.RemoteName}",
                $"Branch:   {remoteBranch.ShortBranchName}",
                $"Full Ref: {remoteBranch.FullName}",
                $"Head:     {remoteBranch.ShortSha}"
            };

            if (remoteBranch.HasLocalBranch)
            {
                lines.Add($"Local:    {remoteBranch.LocalBranchName}");
            }

            if (remoteBranch.IsCheckedOutInWorktree)
            {
                lines.Add($"Worktree: {remoteBranch.CheckedOutWorktreeAlias} ({remoteBranch.CheckedOutWorktreePath})");
            }

            if (!string.IsNullOrWhiteSpace(remoteBranch.LastCommitSubject))
            {
                lines.Add($"Commit:   {remoteBranch.LastCommitSubject}");
            }

            if (!string.IsNullOrWhiteSpace(remoteBranch.LastCommitAuthor))
            {
                lines.Add($"Author:   {remoteBranch.LastCommitAuthor} ({remoteBranch.ActivityText})");
            }

            var vm = new ConfirmActionViewModel(
                title: "Remote Branch Info",
                message: remoteBranch.FullName,
                detail: string.Join(Environment.NewLine, lines),
                detailIsMonospace: true,
                confirmButtonText: "Close",
                showCancelButton: false);

            await ShowConfirmDialogAsync(vm);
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
    private async Task CopySelectedRemoteBranchNameAsync(RemoteBranchItemViewModel? remoteBranch)
    {
        var targetBranch = remoteBranch ?? SelectedRemoteBranch;
        if (targetBranch is null || CopyToClipboardAsync is null)
        {
            return;
        }

        await CopyToClipboardAsync(targetBranch.FullName);
        StatusMessage = $"Copied remote branch name: {targetBranch.FullName}";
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
    private void ToggleCommitBodyExpanded()
    {
        IsCommitBodyExpanded = !IsCommitBodyExpanded;
    }

    private static bool IsLongCommitBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return false;
        }

        if (body.Length > 140)
        {
            return true;
        }

        var lineBreaks = 0;
        foreach (var ch in body)
        {
            if (ch == '\n')
            {
                lineBreaks++;
                if (lineBreaks >= 2)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string TruncateCommitBody(string body)
    {
        const int maxChars = 140;
        const int maxLines = 2;

        var normalized = body.Replace("\r\n", "\n").Trim();
        var lines = normalized.Split('\n');
        var tookLines = lines.Length > maxLines
            ? string.Join('\n', lines.Take(maxLines)).TrimEnd()
            : normalized;

        if (tookLines.Length > maxChars)
        {
            var cut = tookLines.LastIndexOf(' ', maxChars);
            if (cut < maxChars / 2)
            {
                cut = maxChars;
            }

            return tookLines[..cut].TrimEnd() + "…";
        }

        return lines.Length > maxLines ? tookLines + "…" : tookLines;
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
        _openModalCount++;
        try
        {
            await ShowCommitDetailsDialogAsync(vm);
        }
        finally
        {
            _openModalCount--;
        }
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
    private async Task OpenSettingsAsync()
    {
        if (ShowSettingsDialogAsync is null)
        {
            return;
        }

        var settingsVm = new SettingsViewModel(
            currentVersion: _updateService.CurrentVersion,
            autoRefreshEnabled: AutoRefreshEnabled,
            isDarkTheme: IsDarkTheme,
            pullUseRebase: _pullUseRebase,
            pullUpdateSubmodules: _pullUpdateSubmodules,
            onAutoRefreshChanged: value => AutoRefreshEnabled = value,
            onIsDarkThemeChanged: value =>
            {
                if (IsDarkTheme != value)
                {
                    IsDarkTheme = value;
                    ApplyTheme();
                    SaveState();
                }
            },
            onPullUseRebaseChanged: value =>
            {
                if (_pullUseRebase != value)
                {
                    _pullUseRebase = value;
                    SaveState();
                }
            },
            onPullUpdateSubmodulesChanged: value =>
            {
                if (_pullUpdateSubmodules != value)
                {
                    _pullUpdateSubmodules = value;
                    SaveState();
                }
            });

        _openModalCount++;
        try
        {
            await ShowSettingsDialogAsync(settingsVm);
        }
        finally
        {
            _openModalCount--;
        }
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

        IsLoading = true;
        StatusMessage = $"Scanning {folder} for Git repositories...";

        string? scanError = null;
        try
        {
            var found = await _gitService.ScanFolderForRepositoriesAsync(folder);
            if (found.Count == 0)
            {
                scanError = $"No Git repositories found in \"{folder}\".";
                StatusMessage = "Scan finished: 0 repositories found";
            }
            else
            {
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
        }
        catch (Exception ex)
        {
            scanError = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }

        if (!string.IsNullOrWhiteSpace(scanError))
        {
            await ShowErrorModalAsync("Scan Workspace", scanError);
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
            LocalBranchTree = [];
            SelectedWorktree = null;
            SelectedLocalBranch = null;
            SelectedLocalBranchTreeNode = null;
            _collapsedBranchFolders.Clear();
            _branchTreeWasSearchExpanded = false;
            OnPropertyChanged(nameof(HasFilteredWorktrees));
            OnPropertyChanged(nameof(HasFilteredLocalBranches));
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
        if (worktree is null || !worktree.CanPull || IsPulling || IsPushing || IsUpdatingSubmodules)
        {
            return;
        }

        var hasSubmodules = GitWorktreeService.HasSubmodules(worktree.Path);
        var hasDirtySubmodules = worktree.Model.ChangedFiles.Any(f => f.HasSubmoduleDirtyWorkTree);

        var detailLines = new List<string>
        {
            $"Worktree: {worktree.WorktreeAlias}",
            $"Branch:   {worktree.BranchName}",
            $"Upstream: {worktree.UpstreamBranch ?? "(default)"}",
            $"Sync:     {(worktree.HasAheadBehind ? worktree.AheadBehindText : "Up to date")}"
        };

        if (worktree.IsDirty)
        {
            detailLines.Add($"Warning:  {worktree.TotalChanges} uncommitted change(s) in working tree");
        }

        if (hasSubmodules && hasDirtySubmodules)
        {
            detailLines.Add("Warning:  Dirty submodule(s) detected; submodule update will not overwrite local changes");
        }

        AppendIncomingCommitsPreview(detailLines);

        string? successStatus = null;
        var branchPulled = false;
        var dialogVm = new ConfirmActionViewModel(
            title: "Pull Branch",
            message: $"Pull \"{worktree.BranchName}\" from {worktree.UpstreamBranch ?? "upstream"}?",
            detail: string.Join(Environment.NewLine, detailLines),
            detailIsMonospace: true,
            checkboxLabel: "Rebase local commits onto upstream (--rebase)",
            initialCheckboxChecked: _pullUseRebase,
            secondaryCheckboxLabel: hasSubmodules
                ? "Update submodules after pull (git submodule update --recursive)"
                : null,
            initialSecondaryCheckboxChecked: hasSubmodules && _pullUpdateSubmodules,
            confirmButtonText: "Pull",
            isDestructive: false,
            showCancelButton: true,
            confirmButtonTextFactory: useRebase => useRebase ? "Pull (Rebase)" : "Pull (Merge)",
            commandPreviewFactory2: (useRebase, updateSubmodules) =>
            {
                var pullCmd = useRebase ? "git pull --rebase" : "git pull --no-rebase";
                return hasSubmodules && updateSubmodules
                    ? $"{pullCmd} && git submodule update --recursive"
                    : pullCmd;
            },
            executeWithSecondaryAsync: async (useRebase, updateSubmodules) =>
            {
                _pullUseRebase = useRebase;
                if (hasSubmodules)
                {
                    _pullUpdateSubmodules = updateSubmodules;
                }

                SaveState();

                IsPulling = true;
                StatusMessage = useRebase
                    ? $"Pulling (rebase) {worktree.BranchName} in {worktree.WorktreeAlias}..."
                    : $"Pulling (merge) {worktree.BranchName} in {worktree.WorktreeAlias}...";
                try
                {
                    var result = await _gitService.PullWorktreeAsync(worktree.Path, rebase: useRebase);
                    if (!result.IsSuccess)
                    {
                        StatusMessage = $"Pull failed for {worktree.BranchName}";
                        return new ConfirmActionOutcome(false, result.CombinedError);
                    }

                    branchPulled = true;
                    var output = result.StandardOutput.Trim();
                    var mode = useRebase ? "rebase" : "merge";
                    successStatus = string.IsNullOrWhiteSpace(output)
                        ? $"Pulled {worktree.BranchName} ({mode})."
                        : $"Pull ({mode}) {worktree.BranchName}: {output.Split('\n')[0].Trim()}";

                    if (hasSubmodules && updateSubmodules)
                    {
                        StatusMessage = $"Updating submodules in {worktree.WorktreeAlias}...";
                        var subResult = await _gitService.UpdateSubmodulesAsync(
                            worktree.Path,
                            init: false,
                            recursive: true);

                        if (!subResult.IsSuccess)
                        {
                            StatusMessage = $"Pulled {worktree.BranchName}, but submodule update failed";
                            return new ConfirmActionOutcome(
                                false,
                                $"Branch pull succeeded, but submodule update failed:\n\n{subResult.CombinedError}");
                        }

                        successStatus = $"{successStatus} Submodules updated.";
                    }

                    return new ConfirmActionOutcome(true);
                }
                catch (Exception ex)
                {
                    StatusMessage = "Pull failed";
                    return new ConfirmActionOutcome(false, ex.Message);
                }
                finally
                {
                    IsPulling = false;
                }
            });

        var confirmed = await RunConfirmDialogAsync(dialogVm);
        if (confirmed || branchPulled)
        {
            if (confirmed)
            {
                StatusMessage = successStatus ?? $"Pulled {worktree.BranchName}.";
            }

            await RefreshWorktreesAsync();
        }
    }

    [RelayCommand]
    private async Task UpdateSelectedWorktreeSubmodulesAsync()
    {
        var worktree = SelectedWorktree;
        if (worktree is null || !CanUpdateSelectedWorktreeSubmodules)
        {
            return;
        }

        var statuses = await _gitService.GetSubmoduleStatusAsync(worktree.Path);
        var hasUninitialized = statuses.Any(s => s.IsUninitialized);
        var hasDirtySubmodules = worktree.Model.ChangedFiles.Any(f => f.HasSubmoduleDirtyWorkTree);

        var detailLines = new List<string>
        {
            $"Worktree: {worktree.WorktreeAlias}",
            $"Branch:   {worktree.BranchName}"
        };

        if (statuses.Count > 0)
        {
            detailLines.Add(string.Empty);
            detailLines.Add($"Submodules ({statuses.Count}):");
            const int maxShown = 12;
            foreach (var entry in statuses.Take(maxShown))
            {
                detailLines.Add($"  {entry.Path}  [{entry.StatusLabel}]");
            }

            if (statuses.Count > maxShown)
            {
                detailLines.Add($"  ... and {statuses.Count - maxShown} more");
            }
        }
        else
        {
            detailLines.Add("Submodules: .gitmodules detected");
        }

        if (hasDirtySubmodules)
        {
            detailLines.Add(string.Empty);
            detailLines.Add("Warning:  Dirty submodule(s) detected; uncommitted changes will not be overwritten");
        }

        string? successStatus = null;
        var dialogVm = new ConfirmActionViewModel(
            title: "Update Submodules",
            message: $"Update submodules in \"{worktree.WorktreeAlias}\" ({worktree.BranchName})?",
            detail: string.Join(Environment.NewLine, detailLines),
            detailIsMonospace: true,
            checkboxLabel: "Initialize uninitialized submodules (--init)",
            initialCheckboxChecked: hasUninitialized,
            confirmButtonText: "Update Submodules",
            isDestructive: false,
            showCancelButton: true,
            confirmButtonTextFactory: useInit => useInit ? "Init & Update" : "Update Submodules",
            commandPreviewFactory: useInit => useInit
                ? "git submodule update --init --recursive"
                : "git submodule update --recursive",
            executeAsync: async useInit =>
            {
                IsUpdatingSubmodules = true;
                StatusMessage = $"Updating submodules in {worktree.WorktreeAlias}...";
                try
                {
                    var result = await _gitService.UpdateSubmodulesAsync(
                        worktree.Path,
                        init: useInit,
                        recursive: true);

                    if (!result.IsSuccess)
                    {
                        StatusMessage = $"Submodule update failed in {worktree.WorktreeAlias}";
                        return new ConfirmActionOutcome(false, result.CombinedError);
                    }

                    var output = result.StandardOutput.Trim();
                    successStatus = string.IsNullOrWhiteSpace(output)
                        ? $"Submodules are up to date in {worktree.WorktreeAlias}."
                        : $"Submodules updated in {worktree.WorktreeAlias}.";
                    return new ConfirmActionOutcome(true);
                }
                catch (Exception ex)
                {
                    StatusMessage = "Submodule update failed";
                    return new ConfirmActionOutcome(false, ex.Message);
                }
                finally
                {
                    IsUpdatingSubmodules = false;
                }
            });

        if (await RunConfirmDialogAsync(dialogVm))
        {
            StatusMessage = successStatus ?? $"Updated submodules in {worktree.WorktreeAlias}.";
            await RefreshWorktreesAsync();
        }
    }

    [RelayCommand]
    private async Task PullSelectedLocalBranchAsync()
    {
        var branch = SelectedLocalBranch;
        var repo = SelectedRepository;
        if (branch is null || repo is null || !branch.CanPull || IsPulling || IsPushing || IsUpdatingSubmodules)
        {
            return;
        }

        var isCheckedOut = !string.IsNullOrWhiteSpace(branch.CheckedOutWorktreePath)
            && Directory.Exists(branch.CheckedOutWorktreePath);
        var hasSubmodules = isCheckedOut && GitWorktreeService.HasSubmodules(branch.CheckedOutWorktreePath);
        var checkedOutWorktree = isCheckedOut
            ? _allLoadedWorktrees.FirstOrDefault(w =>
                string.Equals(w.Path, branch.CheckedOutWorktreePath, StringComparison.OrdinalIgnoreCase))
            : null;
        var hasDirtySubmodules = checkedOutWorktree?.Model.ChangedFiles.Any(f => f.HasSubmoduleDirtyWorkTree) ?? false;

        var detailLines = new List<string>
        {
            $"Branch:   {branch.Name}",
            $"Upstream: {branch.UpstreamBranch ?? "(default)"}",
            $"Sync:     {(branch.HasAheadBehind ? branch.AheadBehindText : "Up to date")}"
        };

        if (isCheckedOut)
        {
            detailLines.Add($"Worktree: {branch.CheckedOutWorktreeAlias}");
        }
        else
        {
            detailLines.Add("Mode:     In-memory (not checked out in a worktree)");
        }

        if (hasSubmodules && hasDirtySubmodules)
        {
            detailLines.Add("Warning:  Dirty submodule(s) detected; submodule update will not overwrite local changes");
        }

        AppendIncomingCommitsPreview(detailLines);

        var upstreamLabel = branch.UpstreamBranch ?? "upstream";
        string? successStatus = null;
        var branchPulled = false;
        var dialogVm = new ConfirmActionViewModel(
            title: "Pull Local Branch",
            message: $"Pull \"{branch.Name}\" from {upstreamLabel}?",
            detail: string.Join(Environment.NewLine, detailLines),
            detailIsMonospace: true,
            checkboxLabel: "Rebase local commits onto upstream (--rebase)",
            initialCheckboxChecked: _pullUseRebase,
            secondaryCheckboxLabel: hasSubmodules
                ? "Update submodules after pull (git submodule update --recursive)"
                : null,
            initialSecondaryCheckboxChecked: hasSubmodules && _pullUpdateSubmodules,
            confirmButtonText: "Pull",
            isDestructive: false,
            showCancelButton: true,
            confirmButtonTextFactory: useRebase => useRebase ? "Pull (Rebase)" : "Pull (Merge)",
            commandPreviewFactory2: (useRebase, updateSubmodules) =>
            {
                if (!isCheckedOut)
                {
                    return useRebase
                        ? $"git fetch && replay onto {upstreamLabel} (in-memory)"
                        : $"git fetch && merge-tree {upstreamLabel} (in-memory)";
                }

                var pullCmd = useRebase ? "git pull --rebase" : "git pull --no-rebase";
                return hasSubmodules && updateSubmodules
                    ? $"{pullCmd} && git submodule update --recursive"
                    : pullCmd;
            },
            executeWithSecondaryAsync: async (useRebase, updateSubmodules) =>
            {
                _pullUseRebase = useRebase;
                if (hasSubmodules)
                {
                    _pullUpdateSubmodules = updateSubmodules;
                }

                SaveState();

                IsPulling = true;
                StatusMessage = $"Pulling local branch {branch.Name}...";
                try
                {
                    var result = await _gitService.PullLocalBranchAsync(
                        repo.RootPath,
                        branch.Name,
                        branch.CheckedOutWorktreePath,
                        rebase: useRebase);

                    if (!result.IsSuccess)
                    {
                        StatusMessage = $"Pull failed for {branch.Name}";
                        return new ConfirmActionOutcome(false, result.CombinedError);
                    }

                    branchPulled = true;
                    var output = result.StandardOutput.Trim();
                    successStatus = !string.IsNullOrWhiteSpace(output)
                        ? output.Split('\n')[0].Trim()
                        : $"Updated branch {branch.Name} from {upstreamLabel} ({(useRebase ? "rebase" : "merge")}).";

                    if (hasSubmodules && updateSubmodules && !string.IsNullOrWhiteSpace(branch.CheckedOutWorktreePath))
                    {
                        StatusMessage = $"Updating submodules in {branch.CheckedOutWorktreeAlias}...";
                        var subResult = await _gitService.UpdateSubmodulesAsync(
                            branch.CheckedOutWorktreePath,
                            init: false,
                            recursive: true);

                        if (!subResult.IsSuccess)
                        {
                            StatusMessage = $"Pulled {branch.Name}, but submodule update failed";
                            return new ConfirmActionOutcome(
                                false,
                                $"Branch pull succeeded, but submodule update failed:\n\n{subResult.CombinedError}");
                        }

                        successStatus = $"{successStatus} Submodules updated.";
                    }

                    return new ConfirmActionOutcome(true);
                }
                catch (Exception ex)
                {
                    StatusMessage = "Pull failed";
                    return new ConfirmActionOutcome(false, ex.Message);
                }
                finally
                {
                    IsPulling = false;
                }
            });

        var confirmed = await RunConfirmDialogAsync(dialogVm);
        if (confirmed || branchPulled)
        {
            if (confirmed)
            {
                StatusMessage = successStatus ?? $"Updated branch {branch.Name}.";
            }

            await RefreshWorktreesAsync();
        }
    }

    [RelayCommand]
    private async Task PushSelectedWorktreeAsync()
    {
        var worktree = SelectedWorktree;
        if (worktree is null || !worktree.CanPush || IsPushing || IsPulling)
        {
            return;
        }

        string targetLabel;
        string commandPreview;
        if (worktree.HasUpstream)
        {
            targetLabel = worktree.UpstreamBranch!;
            commandPreview = "git push";
        }
        else
        {
            var defaultRemote = await _gitService.GetDefaultRemoteAsync(worktree.Path);
            if (string.IsNullOrWhiteSpace(defaultRemote))
            {
                await ShowErrorModalAsync(
                    "Push Failed",
                    $"Could not push \"{worktree.BranchName}\" from {worktree.WorktreeAlias}.",
                    "No Git remote is configured for this repository.");
                return;
            }

            targetLabel = $"{defaultRemote}/{worktree.BranchName} (new upstream)";
            commandPreview = $"git push -u {defaultRemote} HEAD";
        }

        var outgoingCount = Math.Max(worktree.AheadCount, OutgoingCommitsCount);
        var detailLines = new List<string>
        {
            $"Worktree: {worktree.WorktreeAlias}",
            $"Branch:   {worktree.BranchName}",
            $"Target:   {targetLabel}",
            $"Outgoing: {(outgoingCount > 0 ? $"↑{outgoingCount} commit(s)" : "0 outgoing commits")}"
        };

        AppendOutgoingCommitsPreview(detailLines);

        var dialogVm = new ConfirmActionViewModel(
            title: "Push Branch",
            message: $"Push \"{worktree.BranchName}\" to {targetLabel}?",
            detail: string.Join(Environment.NewLine, detailLines),
            detailIsMonospace: true,
            confirmButtonText: outgoingCount > 0 ? $"Push (↑{outgoingCount})" : "Push",
            isDestructive: false,
            showCancelButton: true,
            commandPreview: commandPreview,
            executeAsync: async _ =>
            {
                IsPushing = true;
                StatusMessage = $"Pushing {worktree.BranchName} from {worktree.WorktreeAlias}...";
                try
                {
                    var result = await _gitService.PushWorktreeAsync(worktree.Path, worktree.HasUpstream);
                    if (!result.IsSuccess)
                    {
                        StatusMessage = $"Push failed for {worktree.BranchName}";
                        return new ConfirmActionOutcome(false, result.CombinedError);
                    }

                    return new ConfirmActionOutcome(true);
                }
                catch (Exception ex)
                {
                    StatusMessage = "Push failed";
                    return new ConfirmActionOutcome(false, ex.Message);
                }
                finally
                {
                    IsPushing = false;
                }
            });

        if (await RunConfirmDialogAsync(dialogVm))
        {
            StatusMessage = $"Pushed {worktree.BranchName}.";
            await RefreshWorktreesAsync();
        }
    }

    [RelayCommand]
    private async Task PushSelectedLocalBranchAsync()
    {
        var branch = SelectedLocalBranch;
        var repo = SelectedRepository;
        if (branch is null || repo is null || !branch.CanPush || IsPushing || IsPulling)
        {
            return;
        }

        var isCheckedOut = !string.IsNullOrWhiteSpace(branch.CheckedOutWorktreePath)
            && Directory.Exists(branch.CheckedOutWorktreePath);

        string targetLabel;
        string commandPreview;
        if (branch.HasUpstream)
        {
            targetLabel = branch.UpstreamBranch!;
            commandPreview = isCheckedOut ? "git push" : $"git push {branch.UpstreamBranch}";
        }
        else
        {
            var defaultRemote = await _gitService.GetDefaultRemoteAsync(repo.RootPath);
            if (string.IsNullOrWhiteSpace(defaultRemote))
            {
                await ShowErrorModalAsync(
                    "Push Failed",
                    $"Could not push local branch \"{branch.Name}\".",
                    "No Git remote is configured for this repository.");
                return;
            }

            targetLabel = $"{defaultRemote}/{branch.Name} (new upstream)";
            commandPreview = isCheckedOut
                ? $"git push -u {defaultRemote} HEAD"
                : $"git push -u {defaultRemote} {branch.Name}";
        }

        var outgoingCount = Math.Max(branch.AheadCount, OutgoingCommitsCount);
        var detailLines = new List<string>
        {
            $"Branch:   {branch.Name}",
            $"Target:   {targetLabel}",
            $"Outgoing: {(outgoingCount > 0 ? $"↑{outgoingCount} commit(s)" : "0 outgoing commits")}"
        };

        if (isCheckedOut)
        {
            detailLines.Add($"Worktree: {branch.CheckedOutWorktreeAlias}");
        }

        AppendOutgoingCommitsPreview(detailLines);

        var dialogVm = new ConfirmActionViewModel(
            title: "Push Local Branch",
            message: $"Push local branch \"{branch.Name}\" to {targetLabel}?",
            detail: string.Join(Environment.NewLine, detailLines),
            detailIsMonospace: true,
            confirmButtonText: outgoingCount > 0 ? $"Push (↑{outgoingCount})" : "Push",
            isDestructive: false,
            showCancelButton: true,
            commandPreview: commandPreview,
            executeAsync: async _ =>
            {
                IsPushing = true;
                StatusMessage = $"Pushing local branch {branch.Name}...";
                try
                {
                    var result = await _gitService.PushLocalBranchAsync(
                        repo.RootPath,
                        branch.Name,
                        branch.HasUpstream,
                        branch.CheckedOutWorktreePath);

                    if (!result.IsSuccess)
                    {
                        StatusMessage = $"Push failed for {branch.Name}";
                        return new ConfirmActionOutcome(false, result.CombinedError);
                    }

                    return new ConfirmActionOutcome(true);
                }
                catch (Exception ex)
                {
                    StatusMessage = "Push failed";
                    return new ConfirmActionOutcome(false, ex.Message);
                }
                finally
                {
                    IsPushing = false;
                }
            });

        if (await RunConfirmDialogAsync(dialogVm))
        {
            StatusMessage = $"Pushed local branch {branch.Name}.";
            await RefreshWorktreesAsync();
        }
    }

    private void AppendIncomingCommitsPreview(List<string> lines, int maxItems = 5)
    {
        if (_allLoadedIncomingCommits.Count == 0)
        {
            return;
        }

        lines.Add(string.Empty);
        lines.Add("Incoming commits:");
        foreach (var commit in _allLoadedIncomingCommits.Take(maxItems))
        {
            var subject = commit.Subject.Length > 52
                ? commit.Subject[..51] + "…"
                : commit.Subject;
            lines.Add($"  • {commit.ShortSha} {subject}");
        }

        if (_allLoadedIncomingCommits.Count > maxItems)
        {
            lines.Add($"  … and {_allLoadedIncomingCommits.Count - maxItems} more");
        }
    }

    private void AppendOutgoingCommitsPreview(List<string> lines, int maxItems = 5)
    {
        var outgoing = _allLoadedCommits.Where(c => c.IsOutgoing).ToList();
        if (outgoing.Count == 0)
        {
            return;
        }

        lines.Add(string.Empty);
        lines.Add("Outgoing commits:");
        foreach (var commit in outgoing.Take(maxItems))
        {
            var subject = commit.Subject.Length > 52
                ? commit.Subject[..51] + "…"
                : commit.Subject;
            lines.Add($"  • {commit.ShortSha} {subject}");
        }

        if (outgoing.Count > maxItems)
        {
            lines.Add($"  … and {outgoing.Count - maxItems} more");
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
            StatusMessage = $"Fetching remotes for {repo.DisplayName}...";
        }

        string? fetchError = null;
        try
        {
            var result = await _gitService.FetchAsync(repo.RootPath);
            if (!result.IsSuccess)
            {
                if (!silent)
                {
                    fetchError = result.CombinedError;
                    StatusMessage = "Fetch failed";
                }
            }
            else
            {
                if (ReferenceEquals(SelectedRepository, repo))
                {
                    await RefreshWorktreesAsync(silent: silent);
                }

                if (!silent)
                {
                    StatusMessage = $"Fetched remotes for {repo.DisplayName}.";
                }
            }
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                fetchError = ex.Message;
                StatusMessage = "Fetch failed";
            }
        }
        finally
        {
            IsFetching = false;
        }

        if (!silent && !string.IsNullOrWhiteSpace(fetchError))
        {
            await ShowErrorModalAsync("Fetch Failed", $"Could not fetch remotes for \"{repo.DisplayName}\".", fetchError);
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

        _openModalCount++;
        string? createdPath;
        try
        {
            createdPath = await ShowCreateWorktreeDialogAsync(CreateWorktree);
        }
        finally
        {
            _openModalCount--;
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

    private async Task<bool> RunConfirmDialogAsync(ConfirmActionViewModel dialogVm)
    {
        if (ShowConfirmDialogAsync is null)
        {
            return false;
        }

        _openModalCount++;
        try
        {
            return await ShowConfirmDialogAsync(dialogVm);
        }
        finally
        {
            _openModalCount--;
        }
    }

    private Task ShowErrorModalAsync(string title, string message, string? detail = null)
    {
        var dialogVm = new ConfirmActionViewModel(
            title: title,
            message: message,
            detail: detail,
            detailIsMonospace: true,
            confirmButtonText: "OK",
            isDestructive: false,
            showCancelButton: false);

        return RunConfirmDialogAsync(dialogVm);
    }

    [RelayCommand]
    private async Task RequestRemoveWorktreeAsync(WorktreeItemViewModel? worktree)
    {
        var target = worktree ?? SelectedWorktree;
        if (target is null || !target.CanRemove)
        {
            return;
        }

        var dialogVm = new ConfirmActionViewModel(
            title: "Remove Worktree",
            message: $"Remove worktree \"{target.SidebarLabel}\"?",
            detail: target.Path,
            detailIsMonospace: true,
            checkboxLabel: "Force remove (--force)",
            initialCheckboxChecked: target.IsDirty,
            confirmButtonText: "Remove Worktree",
            isDestructive: true,
            showCancelButton: true,
            executeAsync: async force =>
            {
                var result = await _gitService.RemoveWorktreeAsync(
                    target.RepositoryRootPath,
                    target.Path,
                    force);

                if (result.IsSuccess)
                {
                    return new ConfirmActionOutcome(true);
                }

                var err = result.CombinedError;
                var suggestForce = !force &&
                                   (err.Contains("modified or untracked", StringComparison.OrdinalIgnoreCase) ||
                                    err.Contains("--force", StringComparison.OrdinalIgnoreCase));

                return new ConfirmActionOutcome(false, err, suggestForce);
            });

        if (await RunConfirmDialogAsync(dialogVm))
        {
            StatusMessage = $"Removed worktree \"{target.SidebarLabel}\".";
            await RefreshWorktreesAsync();
        }
    }

    public async Task CheckoutBranchInWorktreeAsync(LocalBranchItemViewModel branch, WorktreeItemViewModel worktree)
    {
        if (IsGlobalBusy || worktree.IsBare || !worktree.DirectoryExists)
        {
            return;
        }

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
            StatusMessage = $"Checkout failed for \"{branch.Name}\"";
            await ShowErrorModalAsync(
                "Checkout Failed",
                $"Could not checkout \"{branch.Name}\" in {worktree.WorktreeAlias}.",
                errorToShow);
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
            StatusMessage = $"Merge of \"{branch.Name}\" into {worktree.WorktreeAlias} had errors";
            await ShowErrorModalAsync(
                "Merge Failed",
                $"Could not cleanly merge \"{branch.Name}\" into {worktree.WorktreeAlias} ({worktree.BranchName}).",
                errorToShow);
        }
    }

    [RelayCommand]
    private async Task RequestDeleteLocalBranchAsync(LocalBranchItemViewModel? branch)
    {
        var target = branch ?? SelectedLocalBranch;
        if (target is null || target.IsCheckedOutInWorktree)
        {
            return;
        }

        var detail = string.IsNullOrWhiteSpace(target.LastCommitSubject)
            ? null
            : $"Last commit: {target.LastCommitSubject}";

        var dialogVm = new ConfirmActionViewModel(
            title: "Delete Local Branch",
            message: $"Delete local branch \"{target.Name}\"?",
            detail: detail,
            detailIsMonospace: false,
            checkboxLabel: "Force delete (-D)",
            initialCheckboxChecked: false,
            confirmButtonText: "Delete Branch",
            isDestructive: true,
            showCancelButton: true,
            executeAsync: async force =>
            {
                var result = await _gitService.DeleteLocalBranchAsync(
                    target.RepositoryRootPath,
                    target.Name,
                    force);

                if (result.IsSuccess)
                {
                    return new ConfirmActionOutcome(true);
                }

                var err = result.CombinedError;
                var suggestForce = !force &&
                                   err.Contains("not fully merged", StringComparison.OrdinalIgnoreCase);

                return new ConfirmActionOutcome(false, err, suggestForce);
            });

        if (await RunConfirmDialogAsync(dialogVm))
        {
            StatusMessage = $"Deleted local branch \"{target.Name}\".";
            await RefreshWorktreesAsync();
        }
    }

    [RelayCommand]
    private async Task CreateLocalBranchFromRemoteAsync(RemoteBranchItemViewModel? remoteBranch)
    {
        var target = remoteBranch ?? SelectedRemoteBranch;
        if (target is null || target.HasLocalBranch || IsGlobalBusy)
        {
            return;
        }

        IsLoading = true;
        StatusMessage = $"Creating local branch \"{target.ShortBranchName}\" tracking {target.FullName}...";

        string? errorToShow = null;
        try
        {
            var result = await _gitService.CreateLocalBranchFromRemoteAsync(
                target.RepositoryRootPath,
                target.ShortBranchName,
                target.FullName);

            if (!result.IsSuccess)
            {
                errorToShow = result.CombinedError;
            }
            else
            {
                StatusMessage = $"Created local branch \"{target.ShortBranchName}\" tracking {target.FullName}.";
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
            StatusMessage = $"Failed to create local branch \"{target.ShortBranchName}\"";
            await ShowErrorModalAsync(
                "Create Local Branch Failed",
                $"Could not create local branch \"{target.ShortBranchName}\" from \"{target.FullName}\".",
                errorToShow);
            return;
        }

        var createdLocal = FilteredLocalBranches.FirstOrDefault(b =>
            b.Name.Equals(target.ShortBranchName, StringComparison.Ordinal));
        if (createdLocal is not null)
        {
            SelectedLocalBranch = createdLocal;
            SelectedLocalBranchTreeNode = LocalBranchTreeNodeViewModel.FindBranchNode(LocalBranchTree, createdLocal.Name);
        }
    }

    public async Task CheckoutRemoteBranchInWorktreeAsync(RemoteBranchItemViewModel remoteBranch, WorktreeItemViewModel worktree)
    {
        if (IsGlobalBusy || worktree.IsBare || !worktree.DirectoryExists)
        {
            return;
        }

        var localName = remoteBranch.LocalBranchName ?? remoteBranch.ShortBranchName;
        var localExists = remoteBranch.HasLocalBranch;

        IsLoading = true;
        StatusMessage = $"Checking out \"{remoteBranch.FullName}\" in {worktree.WorktreeAlias}...";

        string? errorToShow = null;
        try
        {
            var result = await _gitService.CheckoutRemoteBranchInWorktreeAsync(
                worktree.Path,
                localName,
                remoteBranch.FullName,
                localExists);
            if (!result.IsSuccess)
            {
                errorToShow = result.CombinedError;
            }
            else
            {
                StatusMessage = $"Checked out \"{localName}\" from {remoteBranch.FullName} in {worktree.WorktreeAlias}.";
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
            StatusMessage = $"Checkout failed for \"{remoteBranch.FullName}\"";
            await ShowErrorModalAsync(
                "Checkout Failed",
                $"Could not checkout \"{remoteBranch.FullName}\" in {worktree.WorktreeAlias}.",
                errorToShow);
            return;
        }

        var updated = FilteredWorktrees.FirstOrDefault(w =>
            w.Path.Equals(worktree.Path, StringComparison.OrdinalIgnoreCase));
        if (updated is not null)
        {
            SelectedWorktree = updated;
        }
    }

    public async Task MergeRemoteBranchIntoWorktreeAsync(RemoteBranchItemViewModel remoteBranch, WorktreeItemViewModel worktree)
    {
        if (IsGlobalBusy || worktree.IsBare || !worktree.DirectoryExists)
        {
            return;
        }

        IsLoading = true;
        StatusMessage = $"Merging \"{remoteBranch.FullName}\" into {worktree.WorktreeAlias} ({worktree.BranchName})...";

        string? errorToShow = null;
        try
        {
            var result = await _gitService.MergeBranchIntoWorktreeAsync(worktree.Path, remoteBranch.FullName);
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
                    ? $"Merged \"{remoteBranch.FullName}\" into {worktree.WorktreeAlias} ({worktree.BranchName})."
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
            StatusMessage = $"Merge of \"{remoteBranch.FullName}\" into {worktree.WorktreeAlias} had errors";
            await ShowErrorModalAsync(
                "Merge Failed",
                $"Could not cleanly merge \"{remoteBranch.FullName}\" into {worktree.WorktreeAlias} ({worktree.BranchName}).",
                errorToShow);
        }
    }

    [RelayCommand]
    private async Task RequestDeleteRemoteBranchAsync(RemoteBranchItemViewModel? remoteBranch)
    {
        var target = remoteBranch ?? SelectedRemoteBranch;
        if (target is null)
        {
            return;
        }

        var detail = string.IsNullOrWhiteSpace(target.LastCommitSubject)
            ? $"git push {target.RemoteName} --delete {target.ShortBranchName}"
            : $"Last commit: {target.LastCommitSubject}\n\ngit push {target.RemoteName} --delete {target.ShortBranchName}";

        var dialogVm = new ConfirmActionViewModel(
            title: "Delete Remote Branch",
            message: $"Delete remote branch \"{target.FullName}\" from \"{target.RemoteName}\"?",
            detail: detail,
            detailIsMonospace: true,
            confirmButtonText: "Delete Remote Branch",
            isDestructive: true,
            showCancelButton: true,
            executeAsync: async _ =>
            {
                var result = await _gitService.DeleteRemoteBranchAsync(
                    target.RepositoryRootPath,
                    target.RemoteName,
                    target.ShortBranchName);

                return result.IsSuccess
                    ? new ConfirmActionOutcome(true)
                    : new ConfirmActionOutcome(false, result.CombinedError);
            });

        if (await RunConfirmDialogAsync(dialogVm))
        {
            StatusMessage = $"Deleted remote branch \"{target.FullName}\".";
            await RefreshWorktreesAsync();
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

        var nextLocked = !target.IsLocked;
        var result = await _gitService.SetWorktreeLockAsync(
            target.RepositoryRootPath,
            target.Path,
            nextLocked,
            nextLocked ? "Locked from Agit" : null);

        if (!result.IsSuccess)
        {
            await ShowErrorModalAsync(
                nextLocked ? "Lock Worktree Failed" : "Unlock Worktree Failed",
                $"Could not {(nextLocked ? "lock" : "unlock")} worktree \"{target.Name}\".",
                result.CombinedError);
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

        var result = await _gitService.PruneWorktreesAsync(repo.RootPath);
        if (!result.IsSuccess)
        {
            await ShowErrorModalAsync("Prune Failed", "Could not prune stale worktree metadata.", result.CombinedError);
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

    private async Task<bool> AddRepositoryFromPathAsync(string folderPath)
    {
        var (root, error) = await _gitService.ResolveRepositoryRootWithErrorAsync(folderPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            await ShowErrorModalAsync(
                "Add Repository",
                $"\"{folderPath}\" is not a Git repository (or Git worktree).",
                error);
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
        if (_disposed)
        {
            return;
        }

        CancelAndDispose(ref _refreshCts);
        _refreshCts = new CancellationTokenSource();
        var ct = _refreshCts.Token;

        var repo = SelectedRepository;
        if (repo is null)
        {
            _allLoadedWorktrees.Clear();
            _allLoadedBranches.Clear();
            _allLoadedRemoteBranches.Clear();
            FilteredWorktrees.Clear();
            FilteredLocalBranches.Clear();
            FilteredRemoteBranches.Clear();
            LocalBranchTree = [];
            RemoteBranchTree = [];
            SelectedWorktree = null;
            SelectedLocalBranch = null;
            SelectedLocalBranchTreeNode = null;
            SelectedRemoteBranch = null;
            SelectedRemoteBranchTreeNode = null;
            _collapsedBranchFolders.Clear();
            _collapsedRemoteBranchFolders.Clear();
            _branchTreeWasSearchExpanded = false;
            _remoteBranchTreeWasSearchExpanded = false;
            OnPropertyChanged(nameof(HasFilteredWorktrees));
            OnPropertyChanged(nameof(HasFilteredLocalBranches));
            OnPropertyChanged(nameof(HasFilteredRemoteBranches));
            ClearCommitAndDiffState();
            UpdateCounters();
            return;
        }

        if (!silent)
        {
            IsLoading = true;
            StatusMessage = $"Loading worktrees & branches for {repo.DisplayName}...";
        }

        var prevWorktreePath = SelectedWorktree?.Path;
        var prevBranchName = SelectedLocalBranch?.Name;
        var prevRemoteBranchName = SelectedRemoteBranch?.FullName;
        var prevCommitKey = ActiveSelectedCommit?.Key;
        var prevFilePath = SelectedChangedFile?.SelectionKey;

        try
        {
            var worktreesTask = _gitService.GetWorktreesAsync(repo.RootPath, ct);
            var branchesTask = _gitService.GetLocalBranchesAsync(repo.RootPath, ct);
            var remoteBranchesTask = _gitService.GetRemoteBranchesAsync(repo.RootPath, ct);
            await Task.WhenAll(worktreesTask, branchesTask, remoteBranchesTask);
            ct.ThrowIfCancellationRequested();

            var items = worktreesTask.Result;
            var localBranches = branchesTask.Result;
            var remoteBranches = remoteBranchesTask.Result;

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

            var localByUpstream = new Dictionary<string, LocalBranchItemViewModel>(StringComparer.Ordinal);
            var localByName = new Dictionary<string, LocalBranchItemViewModel>(StringComparer.Ordinal);
            foreach (var lb in _allLoadedBranches)
            {
                localByName.TryAdd(lb.Name, lb);
                if (!string.IsNullOrWhiteSpace(lb.UpstreamBranch))
                {
                    localByUpstream.TryAdd(lb.UpstreamBranch, lb);
                }
            }

            _allLoadedRemoteBranches = remoteBranches
                .Select(rb =>
                {
                    if (!localByUpstream.TryGetValue(rb.FullName, out var matchedLocal))
                    {
                        localByName.TryGetValue(rb.ShortBranchName, out matchedLocal);
                    }

                    return new RemoteBranchItemViewModel(
                        rb,
                        repo.RootPath,
                        matchedLocal?.Name,
                        matchedLocal?.CheckedOutWorktreeAlias,
                        matchedLocal?.CheckedOutWorktreePath);
                })
                .ToList();

            UpdateCounters();
            ApplyFilters(prevWorktreePath, prevBranchName, prevRemoteBranchName, prevCommitKey, prevFilePath, silent);

            LastRefreshedText = DateTime.Now.ToString("HH:mm:ss");
            if (!silent)
            {
                StatusMessage = $"{repo.DisplayName}: {_allLoadedWorktrees.Count} worktree(s), {_allLoadedBranches.Count} local, {_allLoadedRemoteBranches.Count} remote branch(es).";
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
                StatusMessage = "Refresh failed";
                _ = ShowErrorModalAsync("Refresh Failed", "Could not refresh repository state.", ex.Message);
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
        string? preserveRemoteBranchName = null,
        string? preserveCommitKey = null,
        string? preserveFilePath = null,
        bool silent = false)
    {
        var activeWorktreePath = preserveWorktreePath ?? SelectedWorktree?.Path;
        var activeBranchName = preserveBranchName ?? SelectedLocalBranch?.Name;
        var activeRemoteBranchName = preserveRemoteBranchName ?? SelectedRemoteBranch?.FullName;
        var activeCommitKey = preserveCommitKey ?? ActiveSelectedCommit?.Key;
        var activeFile = preserveFilePath ?? SelectedChangedFile?.SelectionKey;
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

        // Filter remote branches
        IEnumerable<RemoteBranchItemViewModel> remoteSource = _allLoadedRemoteBranches;
        if (!string.IsNullOrWhiteSpace(query))
        {
            remoteSource = remoteSource.Where(b =>
                b.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                b.LastCommitSubject.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                b.ShortSha.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (b.CheckedOutWorktreeAlias?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var nextRemoteBranches = remoteSource.ToList();

        var worktreesUnchanged = AreWorktreeListsEquivalent(FilteredWorktrees, nextWorktrees);
        var branchesUnchanged = AreBranchListsEquivalent(FilteredLocalBranches, nextBranches);
        var remoteBranchesUnchanged = AreRemoteBranchListsEquivalent(FilteredRemoteBranches, nextRemoteBranches);
        var isSearching = !string.IsNullOrWhiteSpace(query);
        var branchTreeNeedsRebuild = !branchesUnchanged || isSearching != _branchTreeWasSearchExpanded;
        var remoteTreeNeedsRebuild = !remoteBranchesUnchanged || isSearching != _remoteBranchTreeWasSearchExpanded;

        if (silent && worktreesUnchanged && !branchTreeNeedsRebuild && !remoteTreeNeedsRebuild)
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
        _suppressRemoteBranchSelectionSideEffects = true;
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

            if (branchTreeNeedsRebuild)
            {
                if (!_branchTreeWasSearchExpanded && LocalBranchTree.Count > 0)
                {
                    _collapsedBranchFolders.Clear();
                    LocalBranchTreeNodeViewModel.CollectCollapsedFolders(LocalBranchTree, _collapsedBranchFolders);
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

                LocalBranchTree = LocalBranchTreeNodeViewModel.BuildTree(
                    FilteredLocalBranches,
                    collapsedFolderPaths: _collapsedBranchFolders,
                    expandAll: isSearching);
                _branchTreeWasSearchExpanded = isSearching;
            }

            if (remoteTreeNeedsRebuild)
            {
                if (!_remoteBranchTreeWasSearchExpanded && RemoteBranchTree.Count > 0)
                {
                    _collapsedRemoteBranchFolders.Clear();
                    RemoteBranchTreeNodeViewModel.CollectCollapsedFolders(RemoteBranchTree, _collapsedRemoteBranchFolders);
                }

                if (!remoteBranchesUnchanged)
                {
                    FilteredRemoteBranches.Clear();
                    foreach (var item in nextRemoteBranches)
                    {
                        FilteredRemoteBranches.Add(item);
                    }

                    OnPropertyChanged(nameof(HasFilteredRemoteBranches));
                }

                RemoteBranchTree = RemoteBranchTreeNodeViewModel.BuildTree(
                    FilteredRemoteBranches,
                    collapsedFolderPaths: _collapsedRemoteBranchFolders,
                    expandAll: isSearching);
                _remoteBranchTreeWasSearchExpanded = isSearching;
            }

            // Preserve whichever kind was selected (remote branch, local branch, or worktree).
            if (activeRemoteBranchName is not null && activeWorktreePath is null && activeBranchName is null)
            {
                var matchedRemote = FilteredRemoteBranches.FirstOrDefault(b =>
                    b.FullName.Equals(activeRemoteBranchName, StringComparison.Ordinal));
                if (matchedRemote is not null)
                {
                    SelectedWorktree = null;
                    SelectedLocalBranch = null;
                    SelectedRemoteBranch = matchedRemote;
                }
                else
                {
                    SelectedRemoteBranch = null;
                    SelectedLocalBranch = null;
                    SelectedWorktree = FilteredWorktrees.FirstOrDefault();
                }
            }
            else if (activeBranchName is not null && activeWorktreePath is null)
            {
                var matchedBranch = FilteredLocalBranches.FirstOrDefault(b =>
                    b.Name.Equals(activeBranchName, StringComparison.Ordinal));
                if (matchedBranch is not null)
                {
                    SelectedWorktree = null;
                    SelectedRemoteBranch = null;
                    SelectedLocalBranch = matchedBranch;
                }
                else
                {
                    SelectedLocalBranch = null;
                    SelectedRemoteBranch = null;
                    SelectedWorktree = FilteredWorktrees.FirstOrDefault();
                }
            }
            else
            {
                var matchedWt = activeWorktreePath is not null
                    ? FilteredWorktrees.FirstOrDefault(w => w.Path.Equals(activeWorktreePath, StringComparison.OrdinalIgnoreCase))
                    : null;

                SelectedLocalBranch = null;
                SelectedRemoteBranch = null;
                SelectedWorktree = matchedWt ?? FilteredWorktrees.FirstOrDefault();

                if (SelectedWorktree is null && FilteredLocalBranches.Count > 0)
                {
                    SelectedLocalBranch = FilteredLocalBranches[0];
                }
                else if (SelectedWorktree is null && FilteredRemoteBranches.Count > 0)
                {
                    SelectedRemoteBranch = FilteredRemoteBranches[0];
                }
            }

            SelectedLocalBranchTreeNode = SelectedLocalBranch is not null
                ? LocalBranchTreeNodeViewModel.FindBranchNode(LocalBranchTree, SelectedLocalBranch.Name)
                : null;
            SelectedRemoteBranchTreeNode = SelectedRemoteBranch is not null
                ? RemoteBranchTreeNodeViewModel.FindBranchNode(RemoteBranchTree, SelectedRemoteBranch.FullName)
                : null;
        }
        finally
        {
            _suppressWorktreeSelectionSideEffects = false;
            _suppressBranchSelectionSideEffects = false;
            _suppressRemoteBranchSelectionSideEffects = false;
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
        if (_disposed)
        {
            return;
        }

        CancelAndDispose(ref _commitsCts);
        _commitsCts = new CancellationTokenSource();
        var ct = _commitsCts.Token;

        var gitDir = ActiveGitDirectory;
        var worktree = SelectedWorktree;
        var localBranch = SelectedLocalBranch;
        var remoteBranch = SelectedRemoteBranch;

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
            var revision = worktree is null ? (localBranch?.Name ?? remoteBranch?.FullName) : null;
            var localRefForCompare = worktree is not null ? "HEAD" : localBranch?.Name;
            var upstreamRef = worktree?.UpstreamBranch ?? localBranch?.UpstreamBranch ?? remoteBranch?.FullName;
            var behindCount = worktree?.BehindCount ?? localBranch?.BehindCount ?? 0;
            var aheadCount = worktree?.AheadCount ?? localBranch?.AheadCount ?? 0;

            var logTask = _gitService.GetCommitsAsync(gitDir, limit: DefaultCommitLoadLimit, revision: revision, ct);
            var incomingTask = behindCount > 0 && !string.IsNullOrWhiteSpace(localRefForCompare) && !string.IsNullOrWhiteSpace(upstreamRef)
                ? _gitService.GetIncomingCommitsAsync(gitDir, localRefForCompare, upstreamRef, limit: 50, ct)
                : Task.FromResult<IReadOnlyList<CommitEntry>>([]);
            var outgoingTask = !string.IsNullOrWhiteSpace(localRefForCompare) && worktree is not { IsDetached: true }
                ? _gitService.GetOutgoingCommitShasAsync(gitDir, localRefForCompare, upstreamRef, aheadCount, limit: DefaultCommitLoadLimit, ct)
                : Task.FromResult(new HashSet<string>(StringComparer.Ordinal));

            await Task.WhenAll(logTask, incomingTask, outgoingTask);
            ct.ThrowIfCancellationRequested();

            var logEntries = logTask.Result;
            var incomingEntries = incomingTask.Result;
            var outgoingShas = outgoingTask.Result;

            var activeBranchName = worktree is { IsDetached: false, IsBare: false }
                ? worktree.BranchName
                : localBranch?.Name;

            var localBranchNames = new HashSet<string>(StringComparer.Ordinal);
            var trackedUpstreamBranches = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in _allLoadedBranches)
            {
                if (!string.IsNullOrWhiteSpace(b.Name))
                {
                    localBranchNames.Add(b.Name);
                }

                if (!string.IsNullOrWhiteSpace(b.UpstreamBranch))
                {
                    trackedUpstreamBranches.Add(b.UpstreamBranch);
                }
            }

            foreach (var wt in _allLoadedWorktrees)
            {
                if (!wt.IsDetached && !wt.IsBare && !string.IsNullOrWhiteSpace(wt.BranchName))
                {
                    localBranchNames.Add(wt.BranchName);
                }

                if (!string.IsNullOrWhiteSpace(wt.UpstreamBranch))
                {
                    trackedUpstreamBranches.Add(wt.UpstreamBranch);
                }
            }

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
                        activeUpstreamBranch: upstreamRef,
                        localBranchNames: localBranchNames,
                        trackedUpstreamBranches: trackedUpstreamBranches));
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
                    var isOutgoing = !entry.IsUncommitted && outgoingShas.Contains(entry.FullSha);
                    localList.Add(new CommitItemViewModel(
                        entry,
                        localGraph[i],
                        isBranchHead,
                        activeBranchName,
                        upstreamRef,
                        isOutgoing,
                        localBranchNames,
                        trackedUpstreamBranches));
                }

                return ((IReadOnlyList<CommitItemViewModel>)incomingList, (IReadOnlyList<CommitItemViewModel>)localList);
            }, ct);

            ct.ThrowIfCancellationRequested();

            var headSha = logEntries.Count > 0 ? logEntries[0].FullSha : null;
            var baseUnchanged = AreCommitListsEquivalent(_allLoadedIncomingCommits, nextIncomingCommits)
                && AreCommitListsEquivalent(_allLoadedCommits, nextCommits);

            _allLoadedIncomingCommits = nextIncomingCommits;
            _allLoadedCommits = nextCommits;
            _loadedOutgoingShas = outgoingShas;
            _loadedBranchHeadSha = headSha;
            _loadedActiveBranchName = activeBranchName;
            _loadedActiveUpstreamBranch = upstreamRef;
            _loadedLocalBranchNames = localBranchNames;
            _loadedTrackedUpstreamBranches = trackedUpstreamBranches;

            OnPropertyChanged(nameof(OutgoingCommitsCount));
            OnPropertyChanged(nameof(HasOutgoingCommits));
            OnPropertyChanged(nameof(OutgoingCommitsBadgeText));
            OnPropertyChanged(nameof(SelectedWorktreePushLabel));
            OnPropertyChanged(nameof(SelectedLocalBranchPushLabel));
            OnPropertyChanged(nameof(HighlightPushButton));

            if (silent && baseUnchanged)
            {
                if (ActiveSelectedCommit?.IsUncommitted == true)
                {
                    await LoadFilesForSelectedCommitAsync(ActiveSelectedCommit, silent: true, preserveFilePath: preserveFilePath);
                }

                return;
            }

            if (IsCommitSearchActive && !CommitSearchHelper.Parse(CommitSearchQuery).IsEmpty)
            {
                var parsed = CommitSearchHelper.Parse(CommitSearchQuery);
                if (!parsed.HasFileFilters)
                {
                    ApplyInMemoryCommitSearch(parsed, preserveCommitKey ?? ActiveSelectedCommit?.Key, preserveFilePath);
                }

                CancelAndDispose(ref _commitSearchCts);
                _ = RunDeepCommitSearchAsync(
                    CommitSearchQuery,
                    debounceMs: 0,
                    preserveCommitKey: preserveCommitKey ?? ActiveSelectedCommit?.Key,
                    preserveFilePath: preserveFilePath);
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
        if (_disposed)
        {
            return;
        }

        CancelAndDispose(ref _commitFilesCts);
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

            var activeFilePath = preserveFilePath ?? SelectedChangedFile?.SelectionKey;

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
            var nextTree = await Task.Run(
                () => commit.IsUncommitted
                    ? ChangedFileTreeNodeViewModel.BuildUncommittedTree(nextFiles, collapsedFolders)
                    : ChangedFileTreeNodeViewModel.BuildTree(nextFiles, collapsedFolders),
                ct);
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

                if (nextNode is null && IsCommitSearchActive)
                {
                    var parsedSearch = CommitSearchHelper.Parse(CommitSearchQuery);
                    if (parsedSearch.HasFileFilters)
                    {
                        var matchedFile = ActiveChangedFiles.FirstOrDefault(f =>
                            parsedSearch.FileTerms.Any(term =>
                                f.RelativePath.Contains(term.Trim('*'), StringComparison.OrdinalIgnoreCase)));
                        if (matchedFile is not null)
                        {
                            nextNode = ChangedFileTreeNodeViewModel.FindFileNode(ActiveChangedFileTree, matchedFile.RelativePath);
                        }
                    }
                }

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
            && string.Equals(_loadedDiffFilePath, nextFile.SelectionKey, StringComparison.OrdinalIgnoreCase);

        await LoadDiffForSelectedFileAsync(nextFile, silent: silent || isSameLoadedDiff);
    }

    private async Task LoadDiffForSelectedFileAsync(ChangedFileViewModel? file, bool silent = false)
    {
        if (_disposed)
        {
            return;
        }

        CancelAndDispose(ref _diffCts);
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
            && string.Equals(_loadedDiffFilePath, file.SelectionKey, StringComparison.OrdinalIgnoreCase);

        if (!keepExistingDuringLoad)
        {
            DiffLines = [];
            IsDiffLoading = true;
        }

        try
        {
            var lines = commit.IsUncommitted
                ? await _gitService.GetFileDiffAsync(gitDir, file.Model, ct, file.DiffScope)
                : await _gitService.GetCommitFileDiffAsync(gitDir, commit.FullSha, file.Model, ct);

            ct.ThrowIfCancellationRequested();

            _loadedDiffScopeKey = scopeKey;
            _loadedDiffCommitKey = commit.Key;
            _loadedDiffFilePath = file.SelectionKey;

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
        CancelAndDispose(ref _commitsCts);
        CancelAndDispose(ref _commitSearchCts);
        CancelAndDispose(ref _commitFilesCts);
        CancelAndDispose(ref _diffCts);

        IsCommitSearching = false;
        CommitSearchReachedLimit = false;
        _allLoadedIncomingCommits = [];
        _allLoadedCommits = [];
        _loadedOutgoingShas = new HashSet<string>(StringComparer.Ordinal);
        _loadedBranchHeadSha = null;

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
            OnPropertyChanged(nameof(OutgoingCommitsCount));
            OnPropertyChanged(nameof(HasOutgoingCommits));
            OnPropertyChanged(nameof(OutgoingCommitsBadgeText));
            OnPropertyChanged(nameof(SelectedWorktreePushLabel));
            OnPropertyChanged(nameof(SelectedLocalBranchPushLabel));
            OnPropertyChanged(nameof(HighlightPushButton));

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

    private void RestoreUnfilteredCommits(bool scrollIntoView)
    {
        var previousKey = ActiveSelectedCommit?.Key;
        CommitItemViewModel? nextActiveCommit;

        _suppressCommitSelectionSideEffects = true;
        try
        {
            IncomingCommits = _allLoadedIncomingCommits;
            Commits = _allLoadedCommits;

            var matchedIncoming = previousKey is not null
                ? IncomingCommits.FirstOrDefault(c => string.Equals(c.Key, previousKey, StringComparison.OrdinalIgnoreCase))
                : null;

            if (matchedIncoming is not null)
            {
                SelectedIncomingCommit = matchedIncoming;
                SelectedCommit = null;
                nextActiveCommit = matchedIncoming;
            }
            else
            {
                var matchedLocal = previousKey is not null
                    ? Commits.FirstOrDefault(c => string.Equals(c.Key, previousKey, StringComparison.OrdinalIgnoreCase))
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

        if (scrollIntoView && nextActiveCommit is not null)
        {
            RequestScrollSelectedCommitIntoView?.Invoke();
        }

        if (!string.Equals(previousKey, nextActiveCommit?.Key, StringComparison.OrdinalIgnoreCase))
        {
            _ = LoadFilesForSelectedCommitAsync(nextActiveCommit, silent: false);
        }
    }

    private void ApplyInMemoryCommitSearch(
        ParsedCommitSearch parsed,
        string? preserveCommitKey = null,
        string? preserveFilePath = null)
    {
        var matchingIncomingEntries = _allLoadedIncomingCommits
            .Where(c => CommitSearchHelper.MatchesEntry(c.Model, parsed))
            .Select(c => c.Model)
            .ToList();
        var matchingLocalEntries = _allLoadedCommits
            .Where(c => CommitSearchHelper.MatchesEntry(c.Model, parsed))
            .Select(c => c.Model)
            .ToList();

        var filteredIncoming = BuildSearchCommitViewModels(matchingIncomingEntries);
        var filteredLocal = BuildSearchCommitViewModels(matchingLocalEntries);

        ApplyCommitSearchLists(
            filteredIncoming,
            filteredLocal,
            preserveCommitKey ?? ActiveSelectedCommit?.Key,
            preserveFilePath);
    }

    private async Task RunDeepCommitSearchAsync(
        string query,
        int debounceMs,
        string? preserveCommitKey = null,
        string? preserveFilePath = null)
    {
        if (_disposed)
        {
            return;
        }

        CancelAndDispose(ref _commitSearchCts);
        var cts = new CancellationTokenSource();
        _commitSearchCts = cts;
        var ct = cts.Token;

        var gitDir = ActiveGitDirectory;
        var worktree = SelectedWorktree;
        var localBranch = SelectedLocalBranch;
        var remoteBranch = SelectedRemoteBranch;
        var scopeKey = ActiveScopeKey;

        if (string.IsNullOrWhiteSpace(gitDir) || worktree is { IsBare: true } or { DirectoryExists: false })
        {
            IsCommitSearching = false;
            return;
        }

        var parsed = CommitSearchHelper.Parse(query);
        if (parsed.IsEmpty)
        {
            IsCommitSearching = false;
            return;
        }

        IsCommitSearching = true;
        try
        {
            if (debounceMs > 0)
            {
                await Task.Delay(debounceMs, ct);
            }

            ct.ThrowIfCancellationRequested();

            var revision = worktree is null ? (localBranch?.Name ?? remoteBranch?.FullName) : null;
            var localRefForCompare = worktree is not null ? "HEAD" : localBranch?.Name;
            var upstreamRef = worktree?.UpstreamBranch ?? localBranch?.UpstreamBranch;
            var behindCount = worktree?.BehindCount ?? localBranch?.BehindCount ?? 0;

            var localSearchTask = _gitService.SearchCommitsAsync(
                gitDir,
                query,
                limit: CommitSearchLimit,
                revision: revision,
                cancellationToken: ct);

            var shouldSearchIncoming = (behindCount > 0 || _allLoadedIncomingCommits.Count > 0)
                && !string.IsNullOrWhiteSpace(localRefForCompare)
                && !string.IsNullOrWhiteSpace(upstreamRef);

            var incomingSearchTask = shouldSearchIncoming
                ? _gitService.SearchIncomingCommitsAsync(
                    gitDir,
                    localRefForCompare!,
                    upstreamRef!,
                    query,
                    limit: CommitSearchLimit,
                    cancellationToken: ct)
                : Task.FromResult<IReadOnlyList<CommitEntry>>([]);

            await Task.WhenAll(localSearchTask, incomingSearchTask);
            ct.ThrowIfCancellationRequested();

            var gitEntries = localSearchTask.Result;
            var incomingGitEntries = incomingSearchTask.Result;

            // Verify user didn't switch branch/worktree or change query while git search ran.
            if (!string.Equals(scopeKey, ActiveScopeKey, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(query, CommitSearchQuery, StringComparison.Ordinal))
            {
                return;
            }

            var reachedLimit = gitEntries.Count >= CommitSearchLimit
                || incomingGitEntries.Count >= CommitSearchLimit;

            // Combine git incoming search results with any loaded incoming commits matched by decoration.
            var matchingIncomingEntries = new List<CommitEntry>(incomingGitEntries.Count);
            var seenIncomingShas = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in incomingGitEntries)
            {
                if (seenIncomingShas.Add(entry.FullSha))
                {
                    matchingIncomingEntries.Add(entry);
                }
            }

            if (!parsed.HasFileFilters)
            {
                var extraIncoming = new List<CommitEntry>();
                foreach (var loaded in _allLoadedIncomingCommits)
                {
                    if (seenIncomingShas.Add(loaded.FullSha)
                        && CommitSearchHelper.MatchesEntry(loaded.Model, parsed))
                    {
                        extraIncoming.Add(loaded.Model);
                    }
                }

                if (extraIncoming.Count > 0)
                {
                    matchingIncomingEntries = matchingIncomingEntries
                        .Concat(extraIncoming)
                        .OrderByDescending(c => c.Date ?? DateTimeOffset.MinValue)
                        .Take(CommitSearchLimit)
                        .ToList();
                }
            }

            // Combine git results with any matching loaded local items (such as "Not committed"
            // or commits matched via ref/tag decoration labels) while avoiding duplicates.
            var combinedLocalEntries = new List<CommitEntry>(gitEntries.Count + 4);
            var seenShas = new HashSet<string>(StringComparer.Ordinal);

            if (!parsed.HasFileFilters)
            {
                foreach (var loaded in _allLoadedCommits)
                {
                    if (loaded.IsUncommitted && CommitSearchHelper.MatchesEntry(loaded.Model, parsed))
                    {
                        combinedLocalEntries.Add(loaded.Model);
                        seenShas.Add(loaded.FullSha);
                    }
                }
            }

            foreach (var entry in gitEntries)
            {
                if (seenShas.Add(entry.FullSha))
                {
                    combinedLocalEntries.Add(entry);
                }
            }

            if (!parsed.HasFileFilters)
            {
                var extraLoaded = new List<CommitEntry>();
                foreach (var loaded in _allLoadedCommits)
                {
                    if (!loaded.IsUncommitted
                        && seenShas.Add(loaded.FullSha)
                        && CommitSearchHelper.MatchesEntry(loaded.Model, parsed))
                    {
                        extraLoaded.Add(loaded.Model);
                    }
                }

                if (extraLoaded.Count > 0)
                {
                    // Re-sort real commits by date descending while keeping uncommitted entry on top.
                    var uncommitted = combinedLocalEntries.Where(c => c.IsUncommitted).ToList();
                    var realCommits = combinedLocalEntries
                        .Where(c => !c.IsUncommitted)
                        .Concat(extraLoaded)
                        .OrderByDescending(c => c.Date ?? DateTimeOffset.MinValue)
                        .Take(CommitSearchLimit)
                        .ToList();

                    combinedLocalEntries = new List<CommitEntry>(uncommitted.Count + realCommits.Count);
                    combinedLocalEntries.AddRange(uncommitted);
                    combinedLocalEntries.AddRange(realCommits);
                }
            }

            var (nextIncoming, nextLocal) = await Task.Run(() =>
                (BuildSearchCommitViewModels(matchingIncomingEntries),
                 BuildSearchCommitViewModels(combinedLocalEntries)), ct);

            ct.ThrowIfCancellationRequested();

            CommitSearchReachedLimit = reachedLimit;
            ApplyCommitSearchLists(
                nextIncoming,
                nextLocal,
                preserveCommitKey ?? ActiveSelectedCommit?.Key,
                preserveFilePath);
        }
        catch (OperationCanceledException)
        {
            // Newer search or branch change superseded this search.
        }
        finally
        {
            if (ReferenceEquals(_commitSearchCts, cts))
            {
                IsCommitSearching = false;
            }
        }
    }

    private IReadOnlyList<CommitItemViewModel> BuildSearchCommitViewModels(IReadOnlyList<CommitEntry> entries)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        var flatGraph = CommitGraphBuilder.BuildFlat(entries);
        var items = new List<CommitItemViewModel>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var isBranchHead = !entry.IsUncommitted
                && !entry.IsIncoming
                && _loadedBranchHeadSha is not null
                && string.Equals(entry.FullSha, _loadedBranchHeadSha, StringComparison.Ordinal);
            var isOutgoing = !entry.IsUncommitted
                && !entry.IsIncoming
                && _loadedOutgoingShas.Contains(entry.FullSha);

            items.Add(new CommitItemViewModel(
                entry,
                flatGraph[i],
                isBranchHead,
                _loadedActiveBranchName,
                _loadedActiveUpstreamBranch,
                isOutgoing,
                _loadedLocalBranchNames,
                _loadedTrackedUpstreamBranches));
        }

        return items;
    }

    private void ApplyCommitSearchLists(
        IReadOnlyList<CommitItemViewModel> nextIncoming,
        IReadOnlyList<CommitItemViewModel> nextLocal,
        string? preserveCommitKey,
        string? preserveFilePath)
    {
        var previousKey = ActiveSelectedCommit?.Key;
        var targetKey = preserveCommitKey ?? previousKey;
        CommitItemViewModel? nextActiveCommit;

        _suppressCommitSelectionSideEffects = true;
        try
        {
            IncomingCommits = nextIncoming;
            Commits = nextLocal;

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

                if (matchedLocal is not null || Commits.Count > 0)
                {
                    SelectedIncomingCommit = null;
                    SelectedCommit = matchedLocal ?? Commits.FirstOrDefault();
                    nextActiveCommit = SelectedCommit;
                }
                else
                {
                    SelectedCommit = null;
                    SelectedIncomingCommit = IncomingCommits.FirstOrDefault();
                    nextActiveCommit = SelectedIncomingCommit;
                }
            }
        }
        finally
        {
            _suppressCommitSelectionSideEffects = false;
        }

        if (!string.Equals(previousKey, nextActiveCommit?.Key, StringComparison.OrdinalIgnoreCase))
        {
            _ = LoadFilesForSelectedCommitAsync(nextActiveCommit, silent: false, preserveFilePath: preserveFilePath);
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
                || a.IsOutgoing != b.IsOutgoing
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

    private static bool AreRemoteBranchListsEquivalent(
        IReadOnlyList<RemoteBranchItemViewModel> current,
        IReadOnlyList<RemoteBranchItemViewModel> next)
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
                || !string.Equals(a.LocalBranchName, b.LocalBranchName, StringComparison.Ordinal)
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
        TotalRemoteBranchesCount = _allLoadedRemoteBranches.Count;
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
            IsDarkTheme: IsDarkTheme,
            PullUseRebase: _pullUseRebase,
            PullUpdateSubmodules: _pullUpdateSubmodules);

        _store.Save(state);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _autoRefreshTimer.Stop();
        _autoFetchTimer.Stop();
        _updateCheckTimer.Stop();
        CancelAndDispose(ref _refreshCts);
        CancelAndDispose(ref _commitsCts);
        CancelAndDispose(ref _commitSearchCts);
        CancelAndDispose(ref _commitFilesCts);
        CancelAndDispose(ref _diffCts);
        CancelAndDispose(ref _updateCts);
    }

    private static void CancelAndDispose(ref CancellationTokenSource? cts)
    {
        var current = Interlocked.Exchange(ref cts, null);
        if (current is null)
        {
            return;
        }

        try
        {
            current.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            current.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
