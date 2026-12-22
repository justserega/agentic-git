using Agit.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Agit.ViewModels;

public enum ChangedFileTreeGroupKind
{
    None,
    Conflicts,
    Staged,
    Unstaged
}

public sealed partial class ChangedFileTreeNodeViewModel : ViewModelBase
{
    public string Name { get; }
    public string FullPath { get; }
    public string CollapseKey { get; }
    public ChangedFileTreeGroupKind GroupKind { get; }
    public bool IsGroup => GroupKind != ChangedFileTreeGroupKind.None;
    public bool IsConflictsGroup => GroupKind == ChangedFileTreeGroupKind.Conflicts;
    public bool IsStagedGroup => GroupKind == ChangedFileTreeGroupKind.Staged;
    public bool IsUnstagedGroup => GroupKind == ChangedFileTreeGroupKind.Unstaged;
    public bool IsDirectory { get; }
    public bool IsSubmodule { get; }
    public bool IsRegularDirectory => IsDirectory && !IsSubmodule;
    public bool IsSubmoduleDirectory => IsDirectory && IsSubmodule;
    public bool IsFile => !IsDirectory && !IsGroup;
    public ChangedFileViewModel? File { get; }
    public IReadOnlyList<ChangedFileTreeNodeViewModel> Children { get; }
    public int FileCount { get; }

    public string DisplayLabel => IsGroup || IsDirectory
        ? Name
        : File is not null && !string.IsNullOrEmpty(File.Model.OriginalPath)
            ? $"{Path.GetFileName(File.Model.OriginalPath)} → {Name}"
            : Name;

    public string ToolTipText => IsGroup
        ? $"{Name} ({FileCount})"
        : IsSubmoduleDirectory
            ? $"Git submodule: {FullPath}"
            : File is { IsSubmoduleEntry: true }
                ? $"Git submodule: {File.DisplayPath}"
                : File is { IsInsideSubmodule: true }
                    ? $"{File.DisplayPath} (submodule: {File.Model.SubmodulePath})"
                    : File?.DisplayPath ?? FullPath;

    [ObservableProperty]
    private bool _isExpanded = true;

    private ChangedFileTreeNodeViewModel(
        string name,
        string fullPath,
        string collapseKey,
        ChangedFileTreeGroupKind groupKind,
        bool isDirectory,
        bool isSubmodule,
        ChangedFileViewModel? file,
        IReadOnlyList<ChangedFileTreeNodeViewModel> children,
        int fileCount,
        bool isExpanded)
    {
        Name = name;
        FullPath = fullPath;
        CollapseKey = collapseKey;
        GroupKind = groupKind;
        IsDirectory = isDirectory;
        IsSubmodule = isSubmodule;
        File = file;
        Children = children;
        FileCount = fileCount;
        _isExpanded = isExpanded;
    }

    public static IReadOnlyList<ChangedFileTreeNodeViewModel> BuildTree(
        IReadOnlyList<ChangedFileViewModel> files,
        IReadOnlySet<string>? collapsedFolderPaths = null)
    {
        return BuildTreeInternal(files, collapsedFolderPaths, keyPrefix: null, initialDepth: 0);
    }

    public static IReadOnlyList<ChangedFileTreeNodeViewModel> BuildUncommittedTree(
        IReadOnlyList<ChangedFileViewModel> files,
        IReadOnlySet<string>? collapsedFolderPaths = null)
    {
        if (files.Count == 0)
        {
            return [];
        }

        var conflicts = new List<ChangedFileViewModel>();
        var staged = new List<ChangedFileViewModel>();
        var unstaged = new List<ChangedFileViewModel>();

        foreach (var fileVm in files)
        {
            var model = fileVm.Model;
            if (model.Kind == ChangedFileKind.Conflicted)
            {
                conflicts.Add(new ChangedFileViewModel(model, UncommittedDiffScope.Combined));
                continue;
            }

            if (model.Kind == ChangedFileKind.Untracked)
            {
                unstaged.Add(new ChangedFileViewModel(model, UncommittedDiffScope.Unstaged));
                continue;
            }

            var hasStaged = model.IndexStatus != '.' && model.IndexStatus != '?';
            var hasUnstaged = model.WorkTreeStatus != '.' && model.WorkTreeStatus != '?';

            if (hasStaged)
            {
                staged.Add(new ChangedFileViewModel(model, UncommittedDiffScope.Staged));
            }

            if (hasUnstaged || !hasStaged)
            {
                unstaged.Add(new ChangedFileViewModel(model, UncommittedDiffScope.Unstaged));
            }
        }

        var groups = new List<ChangedFileTreeNodeViewModel>(3);

        void AddGroup(ChangedFileTreeGroupKind kind, string label, string key, List<ChangedFileViewModel> groupFiles)
        {
            if (groupFiles.Count == 0)
            {
                return;
            }

            var collapseKey = $"__group__:{key}";
            var children = BuildTreeInternal(groupFiles, collapsedFolderPaths, keyPrefix: key, initialDepth: 0);
            var isExpanded = collapsedFolderPaths is null || !collapsedFolderPaths.Contains(collapseKey);

            groups.Add(new ChangedFileTreeNodeViewModel(
                name: label,
                fullPath: collapseKey,
                collapseKey: collapseKey,
                groupKind: kind,
                isDirectory: false,
                isSubmodule: false,
                file: null,
                children: children,
                fileCount: groupFiles.Count,
                isExpanded: isExpanded));
        }

        AddGroup(ChangedFileTreeGroupKind.Conflicts, "CONFLICTS", "conflicts", conflicts);
        AddGroup(ChangedFileTreeGroupKind.Staged, "STAGED", "staged", staged);
        AddGroup(ChangedFileTreeGroupKind.Unstaged, "UNSTAGED", "unstaged", unstaged);

        return groups;
    }

    private static IReadOnlyList<ChangedFileTreeNodeViewModel> BuildTreeInternal(
        IReadOnlyList<ChangedFileViewModel> files,
        IReadOnlySet<string>? collapsedFolderPaths,
        string? keyPrefix,
        int initialDepth)
    {
        if (files.Count == 0)
        {
            return [];
        }

        // Auto-expand everything for normal commits; for huge commits (> 80 files),
        // expand only the first level so TreeView stays instant on the UI thread.
        var autoExpandNested = files.Count <= 80;
        var root = new MutableFolder(string.Empty, string.Empty);

        var submoduleFolderPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (!string.IsNullOrWhiteSpace(file.Model.SubmodulePath))
            {
                var subPath = file.Model.SubmodulePath.Replace('\\', '/').Trim('/');
                if (!string.IsNullOrEmpty(subPath))
                {
                    submoduleFolderPaths.Add(subPath);
                }
            }
        }

        foreach (var file in files)
        {
            var normalized = file.RelativePath.Replace('\\', '/').Trim('/');
            if (string.IsNullOrEmpty(normalized))
            {
                continue;
            }

            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            var pathSoFar = string.Empty;

            if (file.Model.IsSubmoduleEntry && submoduleFolderPaths.Contains(normalized))
            {
                // Both a submodule commit-pointer change and dirty inner files exist:
                // place the pointer entry inside the submodule folder so there are no duplicate sibling nodes.
                for (var i = 0; i < segments.Length; i++)
                {
                    var segment = segments[i];
                    pathSoFar = string.IsNullOrEmpty(pathSoFar) ? segment : $"{pathSoFar}/{segment}";

                    if (!current.Folders.TryGetValue(segment, out var childFolder))
                    {
                        childFolder = new MutableFolder(segment, pathSoFar);
                        current.Folders[segment] = childFolder;
                    }

                    if (submoduleFolderPaths.Contains(pathSoFar))
                    {
                        childFolder.IsSubmodule = true;
                    }

                    current = childFolder;
                }

                current.SubmodulePointerFile = (normalized, file);
                continue;
            }

            for (var i = 0; i < segments.Length - 1; i++)
            {
                var segment = segments[i];
                pathSoFar = string.IsNullOrEmpty(pathSoFar) ? segment : $"{pathSoFar}/{segment}";

                if (!current.Folders.TryGetValue(segment, out var childFolder))
                {
                    childFolder = new MutableFolder(segment, pathSoFar);
                    current.Folders[segment] = childFolder;
                }

                if (submoduleFolderPaths.Contains(pathSoFar))
                {
                    childFolder.IsSubmodule = true;
                }

                current = childFolder;
            }

            var fileName = segments[^1];
            current.Files.Add((fileName, normalized, file));
        }

        return BuildChildren(root, collapsedFolderPaths, keyPrefix, depth: initialDepth, autoExpandNested);
    }

    public static ChangedFileTreeNodeViewModel? FindFileNode(
        IEnumerable<ChangedFileTreeNodeViewModel> nodes,
        string keyOrRelativePath)
    {
        return FindFileNodeCore(nodes, keyOrRelativePath, matchSelectionKey: true)
            ?? FindFileNodeCore(nodes, keyOrRelativePath, matchSelectionKey: false);
    }

    private static ChangedFileTreeNodeViewModel? FindFileNodeCore(
        IEnumerable<ChangedFileTreeNodeViewModel> nodes,
        string keyOrRelativePath,
        bool matchSelectionKey)
    {
        foreach (var node in nodes)
        {
            if (node.File is not null)
            {
                var candidate = matchSelectionKey ? node.File.SelectionKey : node.File.RelativePath;
                if (candidate.Equals(keyOrRelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    return node;
                }
            }

            if (node.Children.Count > 0)
            {
                var found = FindFileNodeCore(node.Children, keyOrRelativePath, matchSelectionKey);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    public static ChangedFileTreeNodeViewModel? FindFirstFileNode(
        IEnumerable<ChangedFileTreeNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.File is not null)
            {
                return node;
            }

            if (node.Children.Count > 0)
            {
                var found = FindFirstFileNode(node.Children);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    public static void CollectCollapsedFolders(
        IEnumerable<ChangedFileTreeNodeViewModel> nodes,
        HashSet<string> collapsedPaths)
    {
        foreach (var node in nodes)
        {
            if (node.IsDirectory || node.IsGroup)
            {
                if (!node.IsExpanded)
                {
                    collapsedPaths.Add(node.CollapseKey);
                }

                if (node.Children.Count > 0)
                {
                    CollectCollapsedFolders(node.Children, collapsedPaths);
                }
            }
        }
    }

    private static IReadOnlyList<ChangedFileTreeNodeViewModel> BuildChildren(
        MutableFolder folder,
        IReadOnlySet<string>? collapsedFolderPaths,
        string? keyPrefix,
        int depth,
        bool autoExpandNested)
    {
        var extra = folder.SubmodulePointerFile is not null ? 1 : 0;
        var result = new List<ChangedFileTreeNodeViewModel>(folder.Folders.Count + folder.Files.Count + extra);

        if (folder.SubmodulePointerFile is { } pointer)
        {
            result.Add(new ChangedFileTreeNodeViewModel(
                name: "(submodule commit)",
                fullPath: pointer.FullPath,
                collapseKey: pointer.File.SelectionKey,
                groupKind: ChangedFileTreeGroupKind.None,
                isDirectory: false,
                isSubmodule: false,
                file: pointer.File,
                children: [],
                fileCount: 1,
                isExpanded: false));
        }

        foreach (var childFolder in folder.Folders.Values.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            // Compact single-child directory chains (e.g. "src/Agit/ViewModels"),
            // stopping at submodule boundaries so submodules stay clearly identifiable.
            var compacted = childFolder;
            var compactedName = childFolder.Name;
            while (!compacted.IsSubmodule
                   && compacted.SubmodulePointerFile is null
                   && compacted.Files.Count == 0
                   && compacted.Folders.Count == 1)
            {
                var onlyChild = compacted.Folders.Values.First();
                compactedName = $"{compactedName}/{onlyChild.Name}";
                compacted = onlyChild;
            }

            var subChildren = BuildChildren(compacted, collapsedFolderPaths, keyPrefix, depth + 1, autoExpandNested);
            var totalFiles = subChildren.Sum(c => c.IsDirectory ? c.FileCount : 1);
            var collapseKey = string.IsNullOrEmpty(keyPrefix)
                ? compacted.FullPath
                : $"{keyPrefix}:{compacted.FullPath}";
            var defaultExpanded = autoExpandNested || depth == 0;
            var isExpanded = defaultExpanded && (collapsedFolderPaths is null || !collapsedFolderPaths.Contains(collapseKey));

            result.Add(new ChangedFileTreeNodeViewModel(
                name: compactedName,
                fullPath: compacted.FullPath,
                collapseKey: collapseKey,
                groupKind: ChangedFileTreeGroupKind.None,
                isDirectory: true,
                isSubmodule: compacted.IsSubmodule,
                file: null,
                children: subChildren,
                fileCount: totalFiles,
                isExpanded: isExpanded));
        }

        foreach (var (fileName, fullPath, fileVm) in folder.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            result.Add(new ChangedFileTreeNodeViewModel(
                name: fileName,
                fullPath: fullPath,
                collapseKey: fileVm.SelectionKey,
                groupKind: ChangedFileTreeGroupKind.None,
                isDirectory: false,
                isSubmodule: false,
                file: fileVm,
                children: [],
                fileCount: 1,
                isExpanded: false));
        }

        return result;
    }

    private sealed class MutableFolder(string name, string fullPath)
    {
        public string Name { get; } = name;
        public string FullPath { get; } = fullPath;
        public bool IsSubmodule { get; set; }
        public (string FullPath, ChangedFileViewModel File)? SubmodulePointerFile { get; set; }
        public Dictionary<string, MutableFolder> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Name, string FullPath, ChangedFileViewModel File)> Files { get; } = [];
    }
}
