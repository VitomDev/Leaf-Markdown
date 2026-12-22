namespace LeafMarkdown;

internal static class LocalFiles
{
    private static readonly string[] MarkdownExtensions =
        [".md", ".markdown", ".mdown", ".mkd", ".mkdn", ".mdwn", ".mdtxt", ".mdtext"];

    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon",
        [".avif"] = "image/avif",
        [".svg"] = "image/svg+xml",
    };

    public static bool IsMarkdown(string path) =>
        MarkdownExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static string? ImageMimeType(string path) =>
        ImageTypes.GetValueOrDefault(Path.GetExtension(path));

    // Only paths on a drive letter, or inside the document's own folder (which may be on a network
    // share), are accepted. Anything else (\\server\share, or a device path such as \??\UNC\server\share)
    // could make Windows connect to an arbitrary SMB server and leak NTLM credentials.
    public static string? Resolve(string reference, string documentPath)
    {
        string baseDir = Path.GetDirectoryName(documentPath)!;
        string s = Clean(reference);

        try
        {
            if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || !uri.IsFile) return null;
                s = uri.LocalPath;
            }
            else
            {
                int cut = s.IndexOfAny(['?', '#']);
                if (cut >= 0) s = s[..cut];
                s = Uri.UnescapeDataString(s);
            }

            if (s.Length == 0) return null;

            string full = Path.IsPathFullyQualified(s)
                ? Path.GetFullPath(s)
                : Path.GetFullPath(Path.Combine(baseDir, s.TrimStart('/', '\\')));

            return IsOnDrive(full) || IsInside(full, baseDir) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException)
        {
            return null;
        }
    }

    // Browsers ignore tabs and line breaks inside a URL, so "/<tab>/server/share" is a network path to them.
    public static string Clean(string reference) =>
        reference.Replace("\t", "").Replace("\n", "").Replace("\r", "").Trim();

    private static bool IsOnDrive(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    private static bool IsInside(string path, string dir) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
