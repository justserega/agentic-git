using CommunityToolkit.Mvvm.ComponentModel;

namespace Agit.ViewModels;

public sealed partial class ChangedFileTreeNodeViewModel : ViewModelBase
{
    public string Name { get; }
    public string FullPath { get; }
    public bool IsDirectory { get; }
    public bool IsFile => !IsDirectory;
    public ChangedFileViewModel? File { get; }
    public IReadOnlyList<ChangedFileTreeNodeViewModel> Children { get; }
    public int FileCount { get; }

    public string DisplayLabel => IsDirectory
        ? Name
        : File is not null && !string.IsNullOrEmpty(File.Model.OriginalPath)
            ? $"{Path.GetFileName(File.Model.OriginalPath)} → {Name}"
            : Name;

    public string ToolTipText => File?.DisplayPath ?? FullPath;

    [ObservableProperty]
    private bool _isExpanded = true;

    private ChangedFileTreeNodeViewModel(
        string name,
        string fullPath,
        bool isDirectory,
        ChangedFileViewModel? file,
        IReadOnlyList<ChangedFileTreeNodeViewModel> children,
        int fileCount,
        bool isExpanded)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        File = file;
        Children = children;
        FileCount = fileCount;
        _isExpanded = isExpanded;
    }

    public static IReadOnlyList<ChangedFileTreeNodeViewModel> BuildTree(
        IReadOnlyList<ChangedFileViewModel> files,
        IReadOnlySet<string>? collapsedFolderPaths = null)
    {
        if (files.Count == 0)
        {
            return [];
        }

        // Auto-expand everything for normal commits; for huge commits (> 80 files),
        // expand only the first level so TreeView stays instant on the UI thread.
        var autoExpandNested = files.Count <= 80;
        var root = new MutableFolder(string.Empty, string.Empty);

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

            var fileName = segments[^1];
            current.Files.Add((fileName, normalized, file));
        }

        return BuildChildren(root, collapsedFolderPaths, depth: 0, autoExpandNested);
    }

    public static ChangedFileTreeNodeViewModel? FindFileNode(
        IEnumerable<ChangedFileTreeNodeViewModel> nodes,
        string relativePath)
    {
        foreach (var node in nodes)
        {
            if (node.File is not null &&
                node.File.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }

            if (node.Children.Count > 0)
            {
                var found = FindFileNode(node.Children, relativePath);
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
            if (node.IsDirectory)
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

    private static IReadOnlyList<ChangedFileTreeNodeViewModel> BuildChildren(
        MutableFolder folder,
        IReadOnlySet<string>? collapsedFolderPaths,
        int depth,
        bool autoExpandNested)
    {
        var result = new List<ChangedFileTreeNodeViewModel>(folder.Folders.Count + folder.Files.Count);

        foreach (var childFolder in folder.Folders.Values.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            // Compact single-child directory chains (e.g. "src/Agit/ViewModels").
            var compacted = childFolder;
            var compactedName = childFolder.Name;
            while (compacted.Files.Count == 0 && compacted.Folders.Count == 1)
            {
                var onlyChild = compacted.Folders.Values.First();
                compactedName = $"{compactedName}/{onlyChild.Name}";
                compacted = onlyChild;
            }

            var subChildren = BuildChildren(compacted, collapsedFolderPaths, depth + 1, autoExpandNested);
            var totalFiles = subChildren.Sum(c => c.IsDirectory ? c.FileCount : 1);
            var defaultExpanded = autoExpandNested || depth == 0;
            var isExpanded = defaultExpanded && (collapsedFolderPaths is null || !collapsedFolderPaths.Contains(compacted.FullPath));

            result.Add(new ChangedFileTreeNodeViewModel(
                name: compactedName,
                fullPath: compacted.FullPath,
                isDirectory: true,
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
                isDirectory: false,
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
        public Dictionary<string, MutableFolder> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Name, string FullPath, ChangedFileViewModel File)> Files { get; } = [];
    }
}
