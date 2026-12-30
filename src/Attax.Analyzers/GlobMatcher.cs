using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Attax.Analyzers;

/// <summary>
/// Minimal glob matcher supporting <c>*</c>, <c>**</c>, and <c>?</c> over normalized forward-slash relative paths.
/// Case-insensitive matching is used for cross-platform consistency with Windows Unity projects.
/// </summary>
public sealed class GlobMatcher
{
    public string Pattern { get; }
    private readonly Regex _regex;

    private GlobMatcher(string pattern, Regex regex)
    {
        Pattern = pattern;
        _regex = regex;
    }

    public static bool TryParse(string? rawPattern, out GlobMatcher? matcher, out string? error)
    {
        matcher = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawPattern))
        {
            error = "Glob pattern cannot be empty or whitespace.";
            return false;
        }

        var normalized = NormalizePattern(rawPattern!);

        if (normalized.IndexOf('\0') >= 0 || normalized.IndexOf('\r') >= 0 || normalized.IndexOf('\n') >= 0)
        {
            error = $"Invalid control character in glob pattern '{rawPattern}'.";
            return false;
        }

        if (normalized.Contains("***"))
        {
            error = $"Invalid glob pattern '{rawPattern}': '***' is not supported.";
            return false;
        }

        var regex = BuildRegex(normalized);
        matcher = new GlobMatcher(normalized, regex);
        return true;
    }

    public bool IsMatch(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
            return false;

        var normalized = NormalizePath(relativePath);
        return _regex.IsMatch(normalized);
    }

    public static string NormalizePath(string path)
    {
        var norm = path.Replace('\\', '/').Trim();
        while (norm.StartsWith("./", StringComparison.Ordinal))
            norm = norm.Substring(2);
        return norm.TrimStart('/');
    }

    private static string NormalizePattern(string pattern)
    {
        var norm = pattern.Replace('\\', '/').Trim();
        while (norm.StartsWith("./", StringComparison.Ordinal))
            norm = norm.Substring(2);
        return norm.TrimStart('/');
    }

    private static Regex BuildRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        var i = 0;
        while (i < pattern.Length)
        {
            var c = pattern[i];
            if (c == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    // **/ matches zero or more directories
                    if (i + 2 < pattern.Length && pattern[i + 2] == '/')
                    {
                        sb.Append("(?:.*/)?");
                        i += 3;
                    }
                    else
                    {
                        sb.Append(".*");
                        i += 2;
                    }
                }
                else
                {
                    sb.Append("[^/]*");
                    i++;
                }
            }
            else if (c == '?')
            {
                sb.Append("[^/]");
                i++;
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
                i++;
            }
        }

        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }
}
