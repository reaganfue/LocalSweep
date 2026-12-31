using System.IO;
using System.IO.Enumeration;
using System.Globalization;

namespace LocalSweep;

// Paths are compared as text. Never open, expand or resolve user input against the file system.
internal sealed class Exclusions
{
    private readonly HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> patterns = new(StringComparer.OrdinalIgnoreCase);
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();
    private static readonly char[] InvalidPattern = Invalid.Where(c=>c is not ('*' or '?')).ToArray();

    public string[] Entries => paths.Concat(patterns).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    public Exclusions Copy()
    {
        var copy = new Exclusions();
        copy.Include(this);
        return copy;
    }
    internal void Include(Exclusions other)
    {
        paths.UnionWith(other.paths);
        patterns.UnionWith(other.patterns);
    }

    internal bool ContainsDescendant(string path,bool directory=true)
    {
        foreach(var entry in paths)
            if(Scanner.Within(entry,path)) return true;
        // Keep explicit path guards. A pattern for a deeper level can only
        // overlap a directory, never a file occupying that position.
        if(!directory) return false;
        foreach(var pattern in patterns)
            if(MatchesPattern(pattern,path,descendant:true)) return true;
        return false;
    }

    public bool Matches(string path)
    {
        if (paths.Count != 0)
            for (string? current = path; current != null; current = Path.GetDirectoryName(current))
                if (paths.Contains(current)) return true;
        foreach(var pattern in patterns)
            if(MatchesPattern(pattern,path,descendant:false)) return true;
        return false;
    }

    // Match one component at a time. For a file, the whole pattern must match
    // it or an ancestor. For a possible descendant, the whole parent must match.
    private static bool MatchesPattern(ReadOnlySpan<char> pattern,ReadOnlySpan<char> path,bool descendant)
    {
        if(path.Length<3 || !pattern[..3].Equals(path[..3],StringComparison.OrdinalIgnoreCase)) return false;
        pattern=pattern[3..];
        path=path[3..];
        foreach(var part in pattern.Split('\\'))
        {
            if(path.IsEmpty) return descendant;
            int split=path.IndexOf('\\');
            var name=split<0 ? path : path[..split];
            if(!FileSystemName.MatchesSimpleExpression(pattern[part],name,ignoreCase:true)) return false;
            path=split<0 ? default : path[(split+1)..];
        }
        return !descendant || path.IsEmpty;
    }

    public string? Add(string input)
    {
        var path = Normalize(input);
        if (path == null) return @"請輸入含磁碟代號的完整路徑，例如 C:\Temp。不能使用萬用字元或網路路徑。";
        return paths.Add(path) ? null : "這個路徑已在排除清單中。";
    }

    // Only the exclusion editor and exclusion snapshots may opt into patterns.
    internal string? AddRule(string input)
    {
        if(input.AsSpan().IndexOfAny('*','?')<0) return Add(input);
        if(input.Length is <4 or >32767 || !char.IsAsciiLetter(input[0]) || input[1]!=':' || input[2]!='\\' ||
            input.Any(c=>char.GetUnicodeCategory(c)==UnicodeCategory.Format) ||
            !input[3..].Split('\\').All(ValidPatternPart))
            return @"請使用完整本機路徑，例如 C:\Work\*\log?.txt。不可使用相對路徑、空白路徑段或無效檔名。";
        string pattern=char.ToUpperInvariant(input[0])+input[1..];
        return patterns.Add(pattern) ? null : "這條規則已在排除清單中。";
    }

    private static bool ValidPatternPart(string part)
    {
        if(part.Length is 0 or >255 || part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(InvalidPattern)>=0)
            return false;
        string name=part.Split('.',2)[0].TrimEnd(' ').ToUpperInvariant();
        if(name is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$") return false;
        return !(name.Length==4 && name[..3] is ("COM" or "LPT") && name[3] is (>= '1' and <= '9' or '¹' or '²' or '³'));
    }

    internal static Exclusions Parse(string[] entries,bool allowPatterns,bool requireCanonicalOrder=false)
    {
        const string invalid="路徑無效、重複或清單過長。";
        if(entries is not {Length:<=4096}) throw new InvalidDataException(invalid);
        var result=new Exclusions();
        foreach(string item in entries)
            if(string.IsNullOrEmpty(item) || (allowPatterns ? result.AddRule(item) : result.Add(item))!=null)
                throw new InvalidDataException(invalid);
        var canonical=result.Entries;
        if(requireCanonicalOrder ? !entries.SequenceEqual(canonical,StringComparer.Ordinal) :
            !entries.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(canonical,StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException(invalid);
        return result;
    }

    // The list supplies a stored key. Never reinterpret it as freshly typed input.
    public bool Remove(string path) => paths.Remove(path) || patterns.Remove(path);

    private static string? Normalize(string input)
    {
        // Unicode whitespace (e.g. U+3000) can be part of a Windows folder name.
        string text = input.Trim(' ','\t','\r','\n').Replace('/','\\');
        if (text.Length >= 2 && text[0]=='"' && text[^1]=='"') text = text[1..^1];
        if (text.Length < 3 || !char.IsAsciiLetter(text[0]) || text[1]!=':' || text[2]!='\\') return null;
        var parts = new List<string>();
        foreach (var part in text[3..].Split('\\',StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count-1);
                continue;
            }
            if (part.Length > 255 || part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(Invalid) >= 0) return null;
            parts.Add(part);
        }
        return char.ToUpperInvariant(text[0]) + @":\" + string.Join('\\',parts);
    }
}
