using CommunityToolkit.Mvvm.ComponentModel;

namespace Agit.ViewModels;

public sealed partial class RemoteBranchTreeNodeViewModel : ViewModelBase
{
    public string Name { get; }
    public string FullPath { get; }
    public bool IsFolder { get; }
    public bool IsRemoteRoot { get; }
    public bool IsRegularFolder => IsFolder && !IsRemoteRoot;
    public bool IsBranch => !IsFolder;
    public RemoteBranchItemViewModel? Branch { get; }
    public IReadOnlyList<RemoteBranchTreeNodeViewModel> Children { get; }
    public int BranchCount { get; }

    public string ToolTipText => IsFolder
        ? $"{FullPath} ({BranchCount} {(BranchCount == 1 ? "branch" : "branches")})"
        : Branch is not null && !string.IsNullOrWhiteSpace(Branch.LastCommitSubject)
            ? $"{Branch.FullName} — {Branch.LastCommitSubject}"
            : FullPath;

    [ObservableProperty]
    private bool _isExpanded = true;

    private RemoteBranchTreeNodeViewModel(
        string name,
        string fullPath,
        bool isFolder,
        bool isRemoteRoot,
        RemoteBranchItemViewModel? branch,
        IReadOnlyList<RemoteBranchTreeNodeViewModel> children,
        int branchCount,
        bool isExpanded)
    {
        Name = name;
        FullPath = fullPath;
        IsFolder = isFolder;
        IsRemoteRoot = isRemoteRoot;
        Branch = branch;
        Children = children;
        BranchCount = branchCount;
        _isExpanded = isExpanded;
    }

    public static IReadOnlyList<RemoteBranchTreeNodeViewModel> BuildTree(
        IReadOnlyList<RemoteBranchItemViewModel> branches,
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
            var normalized = branch.FullName.Trim('/');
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

    public static RemoteBranchTreeNodeViewModel? FindBranchNode(
        IEnumerable<RemoteBranchTreeNodeViewModel> nodes,
        string fullBranchName)
    {
        foreach (var node in nodes)
        {
            if (node.Branch is not null &&
                node.Branch.FullName.Equals(fullBranchName, StringComparison.Ordinal))
            {
                return node;
            }

            if (node.Children.Count > 0)
            {
                var found = FindBranchNode(node.Children, fullBranchName);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    public static void CollectCollapsedFolders(
        IEnumerable<RemoteBranchTreeNodeViewModel> nodes,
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

    private static IReadOnlyList<RemoteBranchTreeNodeViewModel> BuildChildren(
        MutableFolder folder,
        IReadOnlySet<string>? collapsedFolderPaths,
        int depth,
        bool autoExpandNested,
        bool expandAll)
    {
        var result = new List<RemoteBranchTreeNodeViewModel>(folder.Branches.Count + folder.Folders.Count);

        var orderedBranches = depth <= 1
            ? folder.Branches
                .OrderBy(b => GetRootBranchPriority(b.Name))
                .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            : folder.Branches
                .OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (leafName, fullPath, branchVm) in orderedBranches)
        {
            result.Add(new RemoteBranchTreeNodeViewModel(
                name: leafName,
                fullPath: fullPath,
                isFolder: false,
                isRemoteRoot: false,
                branch: branchVm,
                children: [],
                branchCount: 1,
                isExpanded: false));
        }

        var orderedFolders = depth == 0
            ? folder.Folders.Values
                .OrderBy(f => f.Name.Equals("origin", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            : folder.Folders.Values
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var childFolder in orderedFolders)
        {
            var isRemoteRoot = depth == 0;
            var compacted = childFolder;
            var compactedName = childFolder.Name;

            if (!isRemoteRoot)
            {
                while (compacted.Branches.Count == 0 && compacted.Folders.Count == 1)
                {
                    var onlyChild = compacted.Folders.Values.First();
                    compactedName = $"{compactedName}/{onlyChild.Name}";
                    compacted = onlyChild;
                }
            }

            var subChildren = BuildChildren(compacted, collapsedFolderPaths, depth + 1, autoExpandNested, expandAll);
            var totalBranches = subChildren.Sum(c => c.IsFolder ? c.BranchCount : 1);
            var defaultExpanded = isRemoteRoot || autoExpandNested;
            var isExpanded = expandAll ||
                             (defaultExpanded && (collapsedFolderPaths is null || !collapsedFolderPaths.Contains(compacted.FullPath)));

            result.Add(new RemoteBranchTreeNodeViewModel(
                name: compactedName,
                fullPath: compacted.FullPath,
                isFolder: true,
                isRemoteRoot: isRemoteRoot,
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
        public List<(string Name, string FullPath, RemoteBranchItemViewModel Branch)> Branches { get; } = [];
    }
}
