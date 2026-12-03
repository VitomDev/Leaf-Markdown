namespace LeafMarkdown;

internal readonly record struct FolderEntry(string Name, string Path, bool IsDirectory);

// One level of the sidebar's folder tree: subfolders and Markdown files. Folders are listed
// lazily as the user expands them, so opening a big folder costs nothing up front.
internal static class FolderListing
{
    private const int MaxEntries = 5000;

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "__pycache__", "$RECYCLE.BIN", "System Volume Information",
    };

    public static List<FolderEntry> List(string dir)
    {
        var dirs = new List<FolderEntry>();
        var files = new List<FolderEntry>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            RecurseSubdirectories = false,
        };

        foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
        {
            // Dot entries are hidden by convention (.git, .vscode), as are Leaf's own temporary files.
            if (info.Name.StartsWith('.')) continue;
            if (info is DirectoryInfo)
            {
                if (!SkippedFolders.Contains(info.Name)) dirs.Add(new FolderEntry(info.Name, info.FullName, true));
            }
            else if (LocalFiles.IsMarkdown(info.Name))
            {
                files.Add(new FolderEntry(info.Name, info.FullName, false));
            }
            if (dirs.Count + files.Count >= MaxEntries) break;
        }

        dirs.Sort((a, b) => NaturalCompare(a.Name, b.Name));
        files.Sort((a, b) => NaturalCompare(a.Name, b.Name));
        dirs.AddRange(files);
        return dirs;
    }

    // "chapter 2" before "chapter 10", like File Explorer.
    public static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int si = i, sj = j;
                while (si < a.Length && a[si] == '0') si++;
                while (sj < b.Length && b[sj] == '0') sj++;
                int ei = si, ej = sj;
                while (ei < a.Length && char.IsAsciiDigit(a[ei])) ei++;
                while (ej < b.Length && char.IsAsciiDigit(b[ej])) ej++;
                int lenA = ei - si, lenB = ej - sj;
                if (lenA != lenB) return lenA.CompareTo(lenB);
                int cmp = string.CompareOrdinal(a, si, b, sj, lenA);
                if (cmp != 0) return cmp;
                i = ei;
                j = ej;
                continue;
            }
            int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
            if (c != 0) return c;
            i++;
            j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
