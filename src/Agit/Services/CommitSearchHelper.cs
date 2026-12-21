using Agit.Models;

namespace Agit.Services;

public sealed record ParsedCommitSearch(
    string RawQuery,
    IReadOnlyList<string> FreeTerms,
    IReadOnlyList<string> AuthorTerms,
    IReadOnlyList<string> FileTerms,
    IReadOnlyList<string> ShaTerms)
{
    public bool IsEmpty =>
        FreeTerms.Count == 0
        && AuthorTerms.Count == 0
        && FileTerms.Count == 0
        && ShaTerms.Count == 0;

    public bool HasFileFilters => FileTerms.Count > 0;
    public bool HasAuthorFilters => AuthorTerms.Count > 0;
    public bool HasShaFilters => ShaTerms.Count > 0;
}

public static class CommitSearchHelper
{
    public static ParsedCommitSearch Parse(string? rawQuery)
    {
        var trimmed = rawQuery?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return new ParsedCommitSearch(string.Empty, [], [], [], []);
        }

        var tokens = Tokenize(trimmed);
        var freeTerms = new List<string>();
        var authorTerms = new List<string>();
        var fileTerms = new List<string>();
        var shaTerms = new List<string>();

        foreach (var token in tokens)
        {
            if (TryExtractPrefix(token, out var prefix, out var value))
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    // User is still typing after e.g. "author:" — ignore empty filter value.
                    continue;
                }

                switch (prefix)
                {
                    case "author":
                    case "by":
                        authorTerms.Add(value);
                        break;
                    case "file":
                    case "path":
                        var normalizedFile = NormalizeFileTerm(value);
                        if (!string.IsNullOrEmpty(normalizedFile))
                        {
                            fileTerms.Add(normalizedFile);
                        }
                        break;
                    case "sha":
                    case "hash":
                    case "commit":
                        shaTerms.Add(value);
                        break;
                }
            }
            else if (!string.IsNullOrWhiteSpace(token))
            {
                freeTerms.Add(token);
            }
        }

        return new ParsedCommitSearch(trimmed, freeTerms, authorTerms, fileTerms, shaTerms);
    }

    public static bool MatchesEntry(CommitEntry entry, ParsedCommitSearch query)
    {
        if (query.IsEmpty)
        {
            return true;
        }

        if (entry.IsUncommitted)
        {
            if (query.HasAuthorFilters || query.HasFileFilters || query.HasShaFilters)
            {
                return false;
            }

            foreach (var term in query.FreeTerms)
            {
                if (!MatchesFreeTerm(entry, term))
                {
                    return false;
                }
            }

            return true;
        }

        foreach (var authorTerm in query.AuthorTerms)
        {
            if (!entry.Author.Contains(authorTerm, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var shaTerm in query.ShaTerms)
        {
            if (!entry.FullSha.Contains(shaTerm, StringComparison.OrdinalIgnoreCase)
                && !entry.ShortSha.Contains(shaTerm, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var term in query.FreeTerms)
        {
            if (!MatchesFreeTerm(entry, term))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsPotentialSha(string token)
    {
        if (token.Length is < 4 or > 40)
        {
            return false;
        }

        foreach (var ch in token)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    public static string BuildGitPathspec(string fileTerm)
    {
        var normalized = NormalizeFileTerm(fileTerm);
        if (string.IsNullOrEmpty(normalized))
        {
            return string.Empty;
        }

        if (normalized.Contains('*') || normalized.Contains('?'))
        {
            return $":(icase){normalized}";
        }

        return $":(icase)*{normalized}*";
    }

    private static bool MatchesFreeTerm(CommitEntry entry, string term)
    {
        if (entry.Subject.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(entry.Body)
            && entry.Body.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (entry.Author.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!entry.IsUncommitted && (entry.FullSha.Contains(term, StringComparison.OrdinalIgnoreCase)
            || entry.ShortSha.Contains(term, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (entry.IsUncommitted && entry.ShortSha.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var dec in entry.Decorations)
        {
            if (dec.Label.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeFileTerm(string value)
    {
        var normalized = value.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized;
    }

    private static bool TryExtractPrefix(string token, out string prefix, out string value)
    {
        var colonIdx = token.IndexOf(':');
        if (colonIdx > 0)
        {
            var candidate = token[..colonIdx].ToLowerInvariant();
            if (candidate is "author" or "by" or "file" or "path" or "sha" or "hash" or "commit")
            {
                prefix = candidate;
                value = token[(colonIdx + 1)..].Trim();
                return true;
            }
        }

        prefix = string.Empty;
        value = string.Empty;
        return false;
    }

    private static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        char? quoteChar = null;

        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];

            if (quoteChar.HasValue)
            {
                if (ch == quoteChar.Value)
                {
                    quoteChar = null;
                }
                else
                {
                    current.Append(ch);
                }

                continue;
            }

            if (ch is '"' or '\'')
            {
                quoteChar = ch;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }
}
