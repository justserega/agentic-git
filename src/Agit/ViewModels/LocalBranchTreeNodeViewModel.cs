using CommunityToolkit.Mvvm.ComponentModel;

namespace Agit.ViewModels;

public sealed partial class LocalBranchTreeNodeViewModel : ViewModelBase
{
    public string Name { get; }
    public string FullPath { get; }
    public bool IsFolder { get; }
    public bool IsBranch => !IsFolder;
    public LocalBranchItemViewModel? Branch { get; }
    public IReadOnlyList<LocalBranchTreeNodeViewModel> Children { get; }
    public int BranchCount { get; }

    public string ToolTipText => IsFolder
        ? $"{FullPath} ({BranchCount} {(BranchCount == 1 ? "branch" : "branches")})"
        : Branch is not null && !string.IsNullOrWhiteSpace(Branch.LastCommitSubject)
            ? $"{Branch.Name} — {Branch.LastCommitSubject}"
            : FullPath;

    [ObservableProperty]
    private bool _isExpanded = true;

    private LocalBranchTreeNodeViewModel(
        string name,
        string fullPath,
        bool isFolder,
        LocalBranchItemViewModel? branch,
        IReadOnlyList<LocalBranchTreeNodeViewModel> children,
        int branchCount,
        bool isExpanded)
    {
        Name = name;
        FullPath = fullPath;
        IsFolder = isFolder;
        Branch = branch;
        Children = children;
        BranchCount = branchCount;
        _isExpanded = isExpanded;
    }

    public static IReadOnlyList<LocalBranchTreeNodeViewModel> BuildTree(
        IReadOnlyList<LocalBranchItemViewModel> branches,
        IReadOnlySet<string>? collapsedFolderPaths = null,
        bool expandAll = false)
    {
        if (branches.Count == 0)
        {
            return [];
        }

        var autoExpandNested = expandAll || branches.Count <= 60;
        var root = new MutableFolder(string.Empty, string.Empty);

        foreach (var branch in branches)
        {
            var normalized = branch.Name.Trim('/');
            if (string.IsNullOrEmpty(normalized))
            {
                continue;
            }

            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            var pathSoFar = string.Empty;

            for (var i = 0; i < segments.Length - 1; i++)
            {
                var segment = segments[i];
                pathSoFar = string.IsNullOrEmpty(pathSoFar) ? segment : $"{pathSoFar}/{segment}";

                if (!current.Folders.TryGetValue(segment, out var childFolder))
                {
                    childFolder = new MutableFolder(segment, pathSoFar);
                    current.Folders[segment] = childFolder;
                }

                current = childFolder;
            }

            var leafName = segments[^1];
            current.Branches.Add((leafName, normalized, branch));
        }

        return BuildChildren(root, collapsedFolderPaths, depth: 0, autoExpandNested, expandAll);
    }

    public static LocalBranchTreeNodeViewModel? FindBranchNode(
        IEnumerable<LocalBranchTreeNodeViewModel> nodes,
        string branchName)
    {
        foreach (var node in nodes)
        {
            if (node.Branch is not null &&
                node.Branch.Name.Equals(branchName, StringComparison.Ordinal))
            {
                return node;
            }

            if (node.Children.Count > 0)
            {
                var found = FindBranchNode(node.Children, branchName);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    public static void CollectCollapsedFolders(
        IEnumerable<LocalBranchTreeNodeViewModel> nodes,
        HashSet<string> collapsedPaths)
    {
        foreach (var node in nodes)
        {
            if (node.IsFolder)
            {
                if (!node.IsExpanded)
                {
                    collapsedPaths.Add(node.FullPath);
                }

                if (node.Children.Count > 0)
                {
                    CollectCollapsedFolders(node.Children, collapsedPaths);
                }
            }
        }
    }

    private static IReadOnlyList<LocalBranchTreeNodeViewModel> BuildChildren(
        MutableFolder folder,
        IReadOnlySet<string>? collapsedFolderPaths,
        int depth,
        bool autoExpandNested,
        bool expandAll)
    {
        var result = new List<LocalBranchTreeNodeViewModel>(folder.Branches.Count + folder.Folders.Count);

        var orderedBranches = depth == 0
            ? folder.Branches
                .OrderBy(b => GetRootBranchPriority(b.Name))
                .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            : folder.Branches
                .OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (leafName, fullPath, branchVm) in orderedBranches)
        {
            result.Add(new LocalBranchTreeNodeViewModel(
                name: leafName,
                fullPath: fullPath,
                isFolder: false,
                branch: branchVm,
                children: [],
                branchCount: 1,
                isExpanded: false));
        }

        foreach (var childFolder in folder.Folders.Values.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            // Compact single-child folder chains (e.g. "feature/v2" when "feature" has no direct branches).
            var compacted = childFolder;
            var compactedName = childFolder.Name;
            while (compacted.Branches.Count == 0 && compacted.Folders.Count == 1)
            {
                var onlyChild = compacted.Folders.Values.First();
                compactedName = $"{compactedName}/{onlyChild.Name}";
                compacted = onlyChild;
            }

            var subChildren = BuildChildren(compacted, collapsedFolderPaths, depth + 1, autoExpandNested, expandAll);
            var totalBranches = subChildren.Sum(c => c.IsFolder ? c.BranchCount : 1);
            var defaultExpanded = autoExpandNested || depth == 0;
            var isExpanded = expandAll ||
                             (defaultExpanded && (collapsedFolderPaths is null || !collapsedFolderPaths.Contains(compacted.FullPath)));

            result.Add(new LocalBranchTreeNodeViewModel(
                name: compactedName,
                fullPath: compacted.FullPath,
                isFolder: true,
                branch: null,
                children: subChildren,
                branchCount: totalBranches,
                isExpanded: isExpanded));
        }

        return result;
    }

    private static int GetRootBranchPriority(string branchName)
    {
        if (branchName.Equals("main", StringComparison.OrdinalIgnoreCase)) return 0;
        if (branchName.Equals("master", StringComparison.OrdinalIgnoreCase)) return 1;
        if (branchName.Equals("develop", StringComparison.OrdinalIgnoreCase)) return 2;
        return 3;
    }

    private sealed class MutableFolder(string name, string fullPath)
    {
        public string Name { get; } = name;
        public string FullPath { get; } = fullPath;
        public Dictionary<string, MutableFolder> Folders { get; } = new(StringComparer.Ordinal);
        public List<(string Name, string FullPath, LocalBranchItemViewModel Branch)> Branches { get; } = [];
    }
}
