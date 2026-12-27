using System.IO;

namespace LocalSweep;

// Paths are compared as text. Never open, expand or resolve user input against the file system.
internal sealed class Exclusions
{
    private readonly HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    public string[] Entries => paths.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    public Exclusions Copy()
    {
        var copy = new Exclusions();
        copy.paths.UnionWith(paths);
        return copy;
    }
    public bool Matches(string path)
    {
        if (paths.Count == 0) return false;
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
            if (paths.Contains(current)) return true;
        return false;
    }

    public string? Add(string input)
    {
        var path = Normalize(input);
        if (path == null) return @"請輸入含磁碟代號的完整路徑，例如 C:\Temp。不能使用萬用字元或網路路徑。";
        return paths.Add(path) ? null : "這個路徑已在排除清單中。";
    }

    // The list supplies a stored key. Never reinterpret it as freshly typed input.
    public bool Remove(string path) => paths.Remove(path);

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
