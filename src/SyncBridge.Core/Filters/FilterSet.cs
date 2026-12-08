using System.Text;
using System.Text.RegularExpressions;

namespace SyncBridge.Core.Filters;

/// <summary>
/// Exclude rules for a job. Each pattern is one of:
/// <list type="bullet">
/// <item><c>Thumbs.db</c>, <c>*.tmp</c>: a file or folder name, matched anywhere.</item>
/// <item><c>/AppData</c>, <c>/Projects/*/bin</c>: a path from the job's root folder.</item>
/// </list>
/// <c>*</c> matches within one name, <c>**</c> matches across folders, <c>?</c> matches one character.
/// Matching ignores letter case.
/// </summary>
public sealed class FilterSet
{
    /// <summary>Internal folder at the root of each side, holding saved history.</summary>
    public const string DataFolder = ".syncdata";

    /// <summary>Suffix used while a file is being copied.</summary>
    public const string PartialSuffix = ".syncpart";

    public static readonly string[] DefaultExcludes =
    [
        "$RECYCLE.BIN",
        "System Volume Information",
        "Thumbs.db",
        "desktop.ini",
        ".DS_Store",
        ".Spotlight-V100",
        ".Trashes",
        ".fseventsd",
        ".TemporaryItems",
        "~$*",
        ".~lock.*#",
    ];

    private readonly List<Regex> _nameRules = new();
    private readonly List<Regex> _pathRules = new();

    public FilterSet(IEnumerable<string> excludes)
    {
        foreach (var raw in excludes)
        {
            var p = raw.Trim();
            if (p.Length == 0 || p.StartsWith('#')) continue;
            p = p.Replace('\\', '/');
            // GoodSync-style "path /AppData" also works.
            if (p.StartsWith("path ", StringComparison.OrdinalIgnoreCase)) p = p[5..].Trim();
            if (p.StartsWith("name ", StringComparison.OrdinalIgnoreCase)) p = p[5..].Trim();

            // Compare names in one Unicode form: macOS may store "é" as two characters, Windows as one.
            p = p.Normalize(NormalizationForm.FormC);
            if (p.Contains('/'))
                _pathRules.Add(ToRegex(p.Trim('/')));
            else
                _nameRules.Add(ToRegex(p));
        }
    }

    public static FilterSet Empty { get; } = new([]);

    /// <summary>SyncBridge's own history folder and part-copied files; always skipped, never counted as "excluded".</summary>
    public static bool IsInternal(string relativePath)
    {
        var p = relativePath.Replace('\\', '/').Trim('/');
        return p.Equals(DataFolder, StringComparison.OrdinalIgnoreCase)
               || p.StartsWith(DataFolder + "/", StringComparison.OrdinalIgnoreCase)
               || p.EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Rule that skips exactly this file or folder (path from the job's top folder).</summary>
    public static string RuleForPath(string relativePath) => "/" + relativePath.Replace('\\', '/').Trim('/');

    /// <summary>Rule that skips every file with this file's extension, or null if it has none.</summary>
    public static string? RuleForExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return string.IsNullOrEmpty(ext) || ext == "." ? null : "*" + ext.ToLowerInvariant();
    }

    /// <summary>True if this file or folder (or any folder above it) is excluded.</summary>
    public bool IsExcluded(string relativePath)
    {
        var segments = relativePath.Replace('\\', '/').Trim('/').Normalize(NormalizationForm.FormC).Split('/');
        if (segments.Length == 0) return false;
        if (segments[0].Equals(DataFolder, StringComparison.OrdinalIgnoreCase)) return true;
        if (segments[^1].EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase)) return true;

        var prefix = new StringBuilder();
        for (var i = 0; i < segments.Length; i++)
        {
            if (i > 0) prefix.Append('/');
            prefix.Append(segments[i]);
            if (MatchesOne(prefix.ToString(), segments[i])) return true;
        }
        return false;
    }

    /// <summary>Checks a single file or folder without walking its parents (used while scanning top-down).</summary>
    public bool IsExcludedEntry(string relativePath, string name)
    {
        if (name.EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase)) return true;
        if (relativePath.Equals(DataFolder, StringComparison.OrdinalIgnoreCase)) return true;
        return MatchesOne(relativePath.Normalize(NormalizationForm.FormC), name.Normalize(NormalizationForm.FormC));
    }

    private bool MatchesOne(string path, string name)
    {
        foreach (var r in _nameRules)
            if (r.IsMatch(name)) return true;
        foreach (var r in _pathRules)
            if (r.IsMatch(path)) return true;
        return false;
    }

    private static Regex ToRegex(string glob)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '*')
            {
                if (i + 1 < glob.Length && glob[i + 1] == '*')
                {
                    sb.Append(".*");
                    i++;
                }
                else sb.Append("[^/]*");
            }
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }
}
