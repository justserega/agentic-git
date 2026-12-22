using System.Globalization;
using System.Text.RegularExpressions;
using Agit.Models;

namespace Agit.Services;

public static partial class GitWorktreeParser
{
    private static readonly (string Token, string Label)[] AgentMarkers =
    [
        ("claude", "Claude"),
        ("cursor", "Cursor"),
        ("codex", "Codex"),
        ("gemini", "Gemini"),
        ("antigravity", "Antigravity"),
        ("copilot", "Copilot"),
        ("aider", "Aider"),
        ("cline", "Cline"),
        ("windsurf", "Windsurf"),
        ("devin", "Devin"),
        ("agent", "Agent")
    ];

    public static IReadOnlyList<RawWorktreeEntry> ParseWorktreeListPorcelain(string output)
    {
        var results = new List<RawWorktreeEntry>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return results;
        }

        string? path = null;
        string? head = null;
        string? branchRef = null;
        var isBare = false;
        var isDetached = false;
        var isLocked = false;
        string? lockReason = null;
        var isPrunable = false;
        string? pruneReason = null;

        void Flush()
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            results.Add(new RawWorktreeEntry(
                Path: NormalizePath(path),
                HeadSha: head,
                BranchRef: branchRef,
                IsBare: isBare,
                IsDetached: isDetached,
                IsLocked: isLocked,
                LockReason: lockReason,
                IsPrunable: isPrunable,
                PruneReason: pruneReason,
                IsMain: results.Count == 0));

            path = null;
            head = null;
            branchRef = null;
            isBare = false;
            isDetached = false;
            isLocked = false;
            lockReason = null;
            isPrunable = false;
            pruneReason = null;
        }

        foreach (var rawLine in output.Replace("\r\n", "\n").Split('\n'))
        {
            if (rawLine.Length == 0)
            {
                Flush();
                continue;
            }

            if (rawLine.StartsWith("worktree ", StringComparison.Ordinal))
            {
                if (path is not null)
                {
                    Flush();
                }

                path = rawLine["worktree ".Length..].Trim();
            }
            else if (rawLine.StartsWith("HEAD ", StringComparison.Ordinal))
            {
                head = rawLine["HEAD ".Length..].Trim();
            }
            else if (rawLine.StartsWith("branch ", StringComparison.Ordinal))
            {
                branchRef = rawLine["branch ".Length..].Trim();
            }
            else if (rawLine.Equals("bare", StringComparison.Ordinal))
            {
                isBare = true;
            }
            else if (rawLine.Equals("detached", StringComparison.Ordinal))
            {
                isDetached = true;
            }
            else if (rawLine.Equals("locked", StringComparison.Ordinal))
            {
                isLocked = true;
            }
            else if (rawLine.StartsWith("locked ", StringComparison.Ordinal))
            {
                isLocked = true;
                lockReason = rawLine["locked ".Length..].Trim();
            }
            else if (rawLine.Equals("prunable", StringComparison.Ordinal))
            {
                isPrunable = true;
            }
            else if (rawLine.StartsWith("prunable ", StringComparison.Ordinal))
            {
                isPrunable = true;
                pruneReason = rawLine["prunable ".Length..].Trim();
            }
        }

        Flush();
        return results;
    }

    public static ParsedWorktreeStatus ParseStatusPorcelainV2(string output)
    {
        string? branchName = null;
        string? upstream = null;
        var ahead = 0;
        var behind = 0;
        var files = new List<ChangedFile>();

        if (string.IsNullOrWhiteSpace(output))
        {
            return new ParsedWorktreeStatus(branchName, upstream, ahead, behind, files);
        }

        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                branchName = line["# branch.head ".Length..].Trim();
            }
            else if (line.StartsWith("# branch.upstream ", StringComparison.Ordinal))
            {
                upstream = line["# branch.upstream ".Length..].Trim();
            }
            else if (line.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                var abParts = line["# branch.ab ".Length..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                foreach (var token in abParts)
                {
                    if (token.StartsWith('+') && int.TryParse(token[1..], out var a))
                    {
                        ahead = a;
                    }
                    else if (token.StartsWith('-') && int.TryParse(token[1..], out var b))
                    {
                        behind = b;
                    }
                }
            }
            else if (line.StartsWith("1 ", StringComparison.Ordinal))
            {
                // Format: 1 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <path>
                var parts = line.Split(' ', 9);
                if (parts.Length == 9 && parts[1].Length >= 2)
                {
                    var x = parts[1][0];
                    var y = parts[1][1];
                    var submoduleState = ParseSubmoduleState(parts[2], parts[3], parts[4], parts[5]);
                    var path = parts[8];
                    files.Add(new ChangedFile(path, null, x, y, ClassifyEntry(x, y), SubmoduleState: submoduleState));
                }
            }
            else if (line.StartsWith("2 ", StringComparison.Ordinal))
            {
                // Format: 2 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <X><score> <path>\t<origPath>
                var parts = line.Split(' ', 10);
                if (parts.Length == 10 && parts[1].Length >= 2)
                {
                    var x = parts[1][0];
                    var y = parts[1][1];
                    var submoduleState = ParseSubmoduleState(parts[2], parts[3], parts[4], parts[5]);
                    var paths = parts[9].Split('\t', 2);
                    var path = paths[0];
                    var origPath = paths.Length > 1 ? paths[1] : null;
                    files.Add(new ChangedFile(path, origPath, x, y, ChangedFileKind.Renamed, SubmoduleState: submoduleState));
                }
            }
            else if (line.StartsWith("u ", StringComparison.Ordinal))
            {
                // Format: u <XY> <sub> <m1> <m2> <m3> <mW> <h1> <h2> <h3> <path>
                var parts = line.Split(' ', 11);
                if (parts.Length == 11 && parts[1].Length >= 2)
                {
                    var x = parts[1][0];
                    var y = parts[1][1];
                    var submoduleState = ParseSubmoduleState(parts[2], parts[3], parts[4], parts[5], parts[6]);
                    files.Add(new ChangedFile(parts[10], null, x, y, ChangedFileKind.Conflicted, SubmoduleState: submoduleState));
                }
            }
            else if (line.StartsWith("? ", StringComparison.Ordinal))
            {
                var path = line[2..];
                files.Add(new ChangedFile(path, null, '?', '?', ChangedFileKind.Untracked));
            }
        }

        return new ParsedWorktreeStatus(branchName, upstream, ahead, behind, files);
    }

    public static IReadOnlyList<DiffLine> ParseDiff(string diffOutput)
    {
        var lines = new List<DiffLine>();
        if (string.IsNullOrEmpty(diffOutput))
        {
            return lines;
        }

        int oldLine = 0;
        int newLine = 0;
        var inHunk = false;

        foreach (var rawLine in diffOutput.Replace("\r\n", "\n").Split('\n'))
        {
            if (rawLine.StartsWith("@@ ", StringComparison.Ordinal))
            {
                var match = HunkHeaderRegex().Match(rawLine);
                if (match.Success)
                {
                    oldLine = int.Parse(match.Groups["old"].Value);
                    newLine = int.Parse(match.Groups["new"].Value);
                    inHunk = true;
                }

                lines.Add(new DiffLine(DiffLineKind.HunkHeader, rawLine));
            }
            else if (rawLine.StartsWith("diff --git ", StringComparison.Ordinal)
                     || rawLine.StartsWith("index ", StringComparison.Ordinal)
                     || rawLine.StartsWith("--- ", StringComparison.Ordinal)
                     || rawLine.StartsWith("+++ ", StringComparison.Ordinal)
                     || rawLine.StartsWith("new file mode ", StringComparison.Ordinal)
                     || rawLine.StartsWith("deleted file mode ", StringComparison.Ordinal))
            {
                inHunk = false;
                lines.Add(new DiffLine(DiffLineKind.FileHeader, rawLine));
            }
            else if (inHunk && rawLine.StartsWith('+'))
            {
                lines.Add(new DiffLine(DiffLineKind.Added, rawLine, "", newLine.ToString()));
                newLine++;
            }
            else if (inHunk && rawLine.StartsWith('-'))
            {
                lines.Add(new DiffLine(DiffLineKind.Removed, rawLine, oldLine.ToString(), ""));
                oldLine++;
            }
            else if (inHunk && rawLine.StartsWith('\\'))
            {
                lines.Add(new DiffLine(DiffLineKind.Info, rawLine));
            }
            else if (inHunk)
            {
                lines.Add(new DiffLine(DiffLineKind.Context, rawLine, oldLine.ToString(), newLine.ToString()));
                oldLine++;
                newLine++;
            }
            else if (rawLine.Length > 0)
            {
                lines.Add(new DiffLine(DiffLineKind.Info, rawLine));
            }
        }

        return lines;
    }

    public static IReadOnlyList<CommitEntry> ParseCommitLog(string output)
    {
        var results = new List<CommitEntry>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return results;
        }

        foreach (var record in output.Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = record.TrimStart('\r', '\n');
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            var fields = trimmed.Split('\u001f', 8);
            if (fields.Length < 5)
            {
                continue;
            }

            var fullSha = fields[0].Trim();
            var shortSha = fields[1].Trim();
            var subject = fields[2].Trim();
            var author = fields[3].Trim();
            DateTimeOffset? date = DateTimeOffset.TryParse(
                fields[4].Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsedDate)
                ? parsedDate
                : null;

            var decorations = new List<CommitDecoration>();
            if (fields.Length >= 6 && !string.IsNullOrWhiteSpace(fields[5]))
            {
                foreach (var rawDec in fields[5].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parsed = ParseDecoration(rawDec.Trim());
                    if (parsed is not null)
                    {
                        decorations.Add(parsed);
                    }
                }
            }

            IReadOnlyList<string> parents = fields.Length >= 7 && !string.IsNullOrWhiteSpace(fields[6])
                ? fields[6].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                : [];

            var body = fields.Length >= 8
                ? fields[7].Trim()
                : string.Empty;

            results.Add(new CommitEntry(
                FullSha: fullSha,
                ShortSha: shortSha,
                Subject: subject,
                Author: author,
                Date: date,
                Decorations: decorations,
                ParentShas: parents,
                Body: body));
        }

        return results;
    }

    public static CommitDecoration? ParseDecoration(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        const string headArrow = "HEAD -> ";
        const string headsPrefix = "refs/heads/";
        const string remotesPrefix = "refs/remotes/";
        const string tagPrefix = "tag: ";
        const string tagsRefPrefix = "refs/tags/";

        if (raw.StartsWith(headArrow, StringComparison.Ordinal))
        {
            var target = raw[headArrow.Length..].Trim();
            if (target.StartsWith(headsPrefix, StringComparison.Ordinal))
            {
                target = target[headsPrefix.Length..];
            }

            return new CommitDecoration(target, CommitDecorationKind.HeadBranch);
        }

        if (raw.Equals("HEAD", StringComparison.Ordinal))
        {
            return new CommitDecoration("HEAD", CommitDecorationKind.HeadBranch);
        }

        if (raw.StartsWith(tagPrefix, StringComparison.Ordinal))
        {
            var tag = raw[tagPrefix.Length..].Trim();
            if (tag.StartsWith(tagsRefPrefix, StringComparison.Ordinal))
            {
                tag = tag[tagsRefPrefix.Length..];
            }

            return new CommitDecoration(tag, CommitDecorationKind.Tag);
        }

        if (raw.StartsWith(remotesPrefix, StringComparison.Ordinal))
        {
            var remoteRef = raw[remotesPrefix.Length..];
            if (remoteRef.EndsWith("/HEAD", StringComparison.Ordinal))
            {
                return null;
            }

            return new CommitDecoration(remoteRef, CommitDecorationKind.RemoteBranch);
        }

        if (raw.StartsWith(headsPrefix, StringComparison.Ordinal))
        {
            return new CommitDecoration(raw[headsPrefix.Length..], CommitDecorationKind.LocalBranch);
        }

        if (raw.EndsWith("/HEAD", StringComparison.Ordinal))
        {
            return null;
        }

        return new CommitDecoration(raw, CommitDecorationKind.LocalBranch);
    }

    public static CommitDetails? ParseCommitDetails(
        string showOutput,
        string? diffStatOutput,
        string? branchesOutput)
    {
        if (string.IsNullOrWhiteSpace(showOutput))
        {
            return null;
        }

        // Format: %H %h %T %P %an %ae %aI %cn %ce %cI %G? %GS %GK %D %s %b (16 fields separated by \x1f)
        var fields = showOutput.Split('\u001f', 16);
        if (fields.Length < 15)
        {
            return null;
        }

        var fullSha = fields[0].Trim();
        var shortSha = fields[1].Trim();
        var treeSha = fields[2].Trim();
        var parents = fields[3].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var authorName = fields[4].Trim();
        var authorEmail = fields[5].Trim();
        var authorDate = ParseIsoDate(fields[6].Trim());
        var committerName = fields[7].Trim();
        var committerEmail = fields[8].Trim();
        var committerDate = ParseIsoDate(fields[9].Trim());
        var sigStatus = fields[10].Trim();
        var signer = string.IsNullOrWhiteSpace(fields[11]) ? null : fields[11].Trim();
        var signingKey = string.IsNullOrWhiteSpace(fields[12]) ? null : fields[12].Trim();

        var decorations = new List<CommitDecoration>();
        if (!string.IsNullOrWhiteSpace(fields[13]))
        {
            foreach (var rawDec in fields[13].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var parsed = ParseDecoration(rawDec.Trim());
                if (parsed is not null)
                {
                    decorations.Add(parsed);
                }
            }
        }

        var subject = fields[14].Trim();
        var body = fields.Length >= 16 ? fields[15].Trim() : string.Empty;

        string? cherryPickedFrom = null;
        var fullMessage = string.IsNullOrEmpty(body) ? subject : $"{subject}\n\n{body}";
        var cpMatch = CherryPickRegex().Match(fullMessage);
        if (cpMatch.Success)
        {
            cherryPickedFrom = cpMatch.Groups["sha"].Value;
        }

        var trailers = new List<string>();
        foreach (var line in body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (TrailerLineRegex().IsMatch(trimmed))
            {
                trailers.Add(trimmed);
            }
        }

        var statLine = string.IsNullOrWhiteSpace(diffStatOutput)
            ? null
            : diffStatOutput
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .LastOrDefault(s => !string.IsNullOrWhiteSpace(s));

        var allBranches = string.IsNullOrWhiteSpace(branchesOutput)
            ? []
            : branchesOutput
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim().TrimStart('*', '+').Trim())
                .Where(b => !string.IsNullOrWhiteSpace(b)
                            && !b.Contains(" -> ", StringComparison.Ordinal)
                            && !b.StartsWith("(HEAD detached", StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .ToList();

        return new CommitDetails(
            FullSha: fullSha,
            ShortSha: shortSha,
            TreeSha: treeSha,
            ParentShas: parents,
            AuthorName: authorName,
            AuthorEmail: authorEmail,
            AuthorDate: authorDate,
            CommitterName: committerName,
            CommitterEmail: committerEmail,
            CommitterDate: committerDate,
            SignatureStatus: sigStatus,
            Signer: signer,
            SigningKey: signingKey,
            Decorations: decorations,
            Subject: subject,
            Body: body,
            CherryPickedFromSha: cherryPickedFrom,
            Trailers: trailers,
            DiffStatSummary: statLine,
            ContainedInBranches: allBranches.Take(16).ToList(),
            TotalContainedBranches: allBranches.Count);
    }

    private static DateTimeOffset? ParseIsoDate(string value)
    {
        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var dt)
            ? dt
            : null;
    }

    public static IReadOnlyList<ChangedFile> ParseCommitRawStatus(string output)
    {
        var files = new List<ChangedFile>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return files;
        }

        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith(':'))
            {
                continue;
            }

            var tabParts = line.Split('\t');
            if (tabParts.Length < 2)
            {
                continue;
            }

            // Format: :<oldMode> <newMode> <oldSha> <newSha> <status>
            var metaParts = tabParts[0][1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (metaParts.Length < 5)
            {
                continue;
            }

            var oldMode = metaParts[0];
            var newMode = metaParts[1];
            var statusToken = metaParts[4].Trim();
            if (string.IsNullOrEmpty(statusToken))
            {
                continue;
            }

            var isSubmodule = string.Equals(oldMode, "160000", StringComparison.Ordinal)
                || string.Equals(newMode, "160000", StringComparison.Ordinal);
            var submoduleState = isSubmodule ? "SC.." : null;

            var statusChar = statusToken[0];
            if ((statusChar == 'R' || statusChar == 'C') && tabParts.Length >= 3)
            {
                var origPath = tabParts[1];
                var newPath = tabParts[2];
                files.Add(new ChangedFile(
                    RelativePath: newPath,
                    OriginalPath: origPath,
                    IndexStatus: statusChar,
                    WorkTreeStatus: '.',
                    Kind: statusChar == 'R' ? ChangedFileKind.Renamed : ChangedFileKind.Added,
                    SubmoduleState: submoduleState));
            }
            else
            {
                var path = tabParts[1];
                var kind = statusChar switch
                {
                    'A' => ChangedFileKind.Added,
                    'D' => ChangedFileKind.Deleted,
                    'R' => ChangedFileKind.Renamed,
                    _ => ChangedFileKind.Modified
                };

                files.Add(new ChangedFile(
                    RelativePath: path,
                    OriginalPath: null,
                    IndexStatus: statusChar,
                    WorkTreeStatus: '.',
                    Kind: kind,
                    SubmoduleState: submoduleState));
            }
        }

        return files;
    }

    public static IReadOnlyList<ChangedFile> ParseCommitNameStatus(string output)
    {
        var files = new List<ChangedFile>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return files;
        }

        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length < 2)
            {
                continue;
            }

            var statusToken = parts[0].Trim();
            if (string.IsNullOrEmpty(statusToken))
            {
                continue;
            }

            var statusChar = statusToken[0];
            if ((statusChar == 'R' || statusChar == 'C') && parts.Length >= 3)
            {
                var origPath = parts[1];
                var newPath = parts[2];
                files.Add(new ChangedFile(
                    RelativePath: newPath,
                    OriginalPath: origPath,
                    IndexStatus: statusChar,
                    WorkTreeStatus: '.',
                    Kind: statusChar == 'R' ? ChangedFileKind.Renamed : ChangedFileKind.Added));
            }
            else
            {
                var path = parts[1];
                var kind = statusChar switch
                {
                    'A' => ChangedFileKind.Added,
                    'D' => ChangedFileKind.Deleted,
                    'R' => ChangedFileKind.Renamed,
                    _ => ChangedFileKind.Modified
                };

                files.Add(new ChangedFile(
                    RelativePath: path,
                    OriginalPath: null,
                    IndexStatus: statusChar,
                    WorkTreeStatus: '.',
                    Kind: kind));
            }
        }

        return files;
    }

    public static IReadOnlyList<LocalBranchInfo> ParseLocalBranches(string output)
    {
        var branches = new List<LocalBranchInfo>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return branches;
        }

        foreach (var record in output.Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = record.TrimStart('\r', '\n');
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            var fields = trimmed.Split('\u001f');
            if (fields.Length < 5)
            {
                continue;
            }

            var name = fields[0].Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var shortSha = fields[1].Trim();
            var subject = fields[2].Trim();
            var author = fields[3].Trim();
            DateTimeOffset? date = DateTimeOffset.TryParse(
                fields[4].Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsedDate)
                ? parsedDate
                : null;

            var upstream = fields.Length >= 6 && !string.IsNullOrWhiteSpace(fields[5])
                ? fields[5].Trim()
                : null;

            var ahead = 0;
            var behind = 0;
            var gone = false;
            if (fields.Length >= 7 && !string.IsNullOrWhiteSpace(fields[6]))
            {
                var track = fields[6].Trim();
                gone = track.Contains("gone", StringComparison.OrdinalIgnoreCase);

                var aheadMatch = AheadTrackRegex().Match(track);
                if (aheadMatch.Success)
                {
                    ahead = int.Parse(aheadMatch.Groups["n"].Value, CultureInfo.InvariantCulture);
                }

                var behindMatch = BehindTrackRegex().Match(track);
                if (behindMatch.Success)
                {
                    behind = int.Parse(behindMatch.Groups["n"].Value, CultureInfo.InvariantCulture);
                }
            }

            branches.Add(new LocalBranchInfo(
                Name: name,
                ShortSha: shortSha,
                LastCommitSubject: subject,
                LastCommitAuthor: author,
                LastCommitDate: date,
                UpstreamBranch: upstream,
                AheadCount: ahead,
                BehindCount: behind,
                IsUpstreamGone: gone));
        }

        return branches;
    }

    public static IReadOnlyList<RemoteBranchInfo> ParseRemoteBranches(string output)
    {
        var branches = new List<RemoteBranchInfo>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return branches;
        }

        foreach (var record in output.Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = record.TrimStart('\r', '\n');
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            var fields = trimmed.Split('\u001f');
            if (fields.Length < 5)
            {
                continue;
            }

            var fullName = fields[0].Trim();
            if (string.IsNullOrWhiteSpace(fullName)
                || fullName.EndsWith("/HEAD", StringComparison.Ordinal))
            {
                continue;
            }

            var slashIdx = fullName.IndexOf('/');
            if (slashIdx <= 0 || slashIdx >= fullName.Length - 1)
            {
                continue;
            }

            var remoteName = fullName[..slashIdx];
            var shortBranchName = fullName[(slashIdx + 1)..];
            var shortSha = fields[1].Trim();
            var subject = fields[2].Trim();
            var author = fields[3].Trim();
            DateTimeOffset? date = DateTimeOffset.TryParse(
                fields[4].Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsedDate)
                ? parsedDate
                : null;

            branches.Add(new RemoteBranchInfo(
                FullName: fullName,
                RemoteName: remoteName,
                ShortBranchName: shortBranchName,
                ShortSha: shortSha,
                LastCommitSubject: subject,
                LastCommitAuthor: author,
                LastCommitDate: date));
        }

        return branches;
    }

    public static string FormatBranchName(string? branchRef, bool isDetached, bool isBare)
    {
        if (isBare)
        {
            return "(bare)";
        }

        if (isDetached || string.IsNullOrWhiteSpace(branchRef))
        {
            return "(detached HEAD)";
        }

        const string headsPrefix = "refs/heads/";
        return branchRef.StartsWith(headsPrefix, StringComparison.Ordinal)
            ? branchRef[headsPrefix.Length..]
            : branchRef;
    }

    public static string? DetectAgentHint(string path, string? branchName)
    {
        var haystack = $"{path} {branchName}".ToLowerInvariant();
        foreach (var (token, label) in AgentMarkers)
        {
            if (ContainsToken(haystack, token))
            {
                return label;
            }
        }

        return null;
    }

    private static bool ContainsToken(string haystack, string token)
    {
        var index = haystack.IndexOf(token, StringComparison.Ordinal);
        while (index >= 0)
        {
            var leftOk = index == 0 || !char.IsLetterOrDigit(haystack[index - 1]);
            var rightIdx = index + token.Length;
            var rightOk = rightIdx >= haystack.Length || !char.IsLetterOrDigit(haystack[rightIdx]);
            if (leftOk && rightOk)
            {
                return true;
            }

            index = haystack.IndexOf(token, index + 1, StringComparison.Ordinal);
        }

        return false;
    }

    private static ChangedFileKind ClassifyEntry(char x, char y)
    {
        if (x == 'A' && y == '.')
        {
            return ChangedFileKind.Added;
        }

        if (x == 'D' || y == 'D')
        {
            return ChangedFileKind.Deleted;
        }

        if (x != '.' && y != '.')
        {
            return ChangedFileKind.StagedAndModified;
        }

        if (x != '.')
        {
            return ChangedFileKind.Staged;
        }

        return ChangedFileKind.Modified;
    }

    private static string? ParseSubmoduleState(string subField, params string[] modes)
    {
        if (!string.IsNullOrEmpty(subField) && subField.StartsWith('S'))
        {
            return subField;
        }

        foreach (var mode in modes)
        {
            if (string.Equals(mode, "160000", StringComparison.Ordinal))
            {
                return "S...";
            }
        }

        return null;
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path;
        }
    }

    [GeneratedRegex(@"^@@ -(?<old>\d+)(?:,\d+)? \+(?<new>\d+)(?:,\d+)? @@")]
    private static partial Regex HunkHeaderRegex();

    [GeneratedRegex(@"ahead (?<n>\d+)")]
    private static partial Regex AheadTrackRegex();

    [GeneratedRegex(@"behind (?<n>\d+)")]
    private static partial Regex BehindTrackRegex();

    [GeneratedRegex(@"cherry[- ]picked from (?:commit )?(?<sha>[0-9a-fA-F]{7,40})", RegexOptions.IgnoreCase)]
    private static partial Regex CherryPickRegex();

    [GeneratedRegex(@"^(Co-authored-by|Signed-off-by|Reviewed-by|Acked-by|Tested-by|Reported-by|Cherry-picked-by|Change-Id|Closes|Fixes|Refs):\s+.+$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailerLineRegex();
}
