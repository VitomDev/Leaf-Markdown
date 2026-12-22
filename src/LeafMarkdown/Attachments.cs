using System.Globalization;

namespace LeafMarkdown;

// Images pasted or dropped into the editor. They're kept next to the document so the
// Markdown stays portable: pasted ones go to an "assets" folder beside it, dropped files
// are linked where they are when they're already inside the document's folder, or copied
// to "assets" when they aren't.
internal static class Attachments
{
    public const string FolderName = "assets";
    public const long MaxImageBytes = 50L * 1024 * 1024;

    private static readonly Dictionary<string, string> PastedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/gif"] = ".gif",
        ["image/webp"] = ".webp",
        ["image/bmp"] = ".bmp",
        ["image/avif"] = ".avif",
    };

    public static bool IsPastableImage(string mime) => PastedExtensions.ContainsKey(mime);

    // Saves a pasted image and returns its Markdown, e.g. ![](assets/image-20261203-104512.png).
    public static string SavePasted(string documentPath, byte[] data, string mime, DateTime now)
    {
        string dir = Path.Combine(Path.GetDirectoryName(documentPath)!, FolderName);
        Directory.CreateDirectory(dir);
        string target = UniquePath(dir, "image-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture), PastedExtensions[mime]);
        File.WriteAllBytes(target, data);
        return ImageMarkdown(documentPath, target, "");
    }

    // Markdown for a file dropped into the editor: an image embed for images, a link for anything else.
    public static string ForDroppedFile(string documentPath, string file)
    {
        string docDir = Path.GetDirectoryName(documentPath)!;
        bool image = LocalFiles.ImageMimeType(file) != null;
        string target = file;
        if (image && !IsInside(file, docDir))
        {
            string dir = Path.Combine(docDir, FolderName);
            Directory.CreateDirectory(dir);
            target = UniquePath(dir, Path.GetFileNameWithoutExtension(file), Path.GetExtension(file));
            File.Copy(file, target);
        }

        string alt = Path.GetFileNameWithoutExtension(file);
        return image ? ImageMarkdown(documentPath, target, alt) : $"[{EscapeText(Path.GetFileName(file))}]({RelativeLink(documentPath, target)})";
    }

    public static string ImageMarkdown(string documentPath, string imagePath, string alt) =>
        $"![{EscapeText(alt)}]({RelativeLink(documentPath, imagePath)})";

    // A link destination relative to the document, with forward slashes and the characters that
    // would end a Markdown link, or start a query or a fragment, escaped. Falls back to a file: URI
    // on another drive.
    public static string RelativeLink(string documentPath, string target)
    {
        string docDir = Path.GetDirectoryName(documentPath)!;
        string rel = Path.GetRelativePath(docDir, target);
        if (Path.IsPathFullyQualified(rel)) return new Uri(target).AbsoluteUri;
        return rel.Replace('\\', '/').Replace("%", "%25").Replace("#", "%23").Replace("?", "%3F").Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29").Replace("<", "%3C").Replace(">", "%3E");
    }

    private static string EscapeText(string text) => text.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");

    private static bool IsInside(string path, string dir) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static string UniquePath(string dir, string stem, string ext)
    {
        string path = Path.Combine(dir, stem + ext);
        for (int n = 2; File.Exists(path) || Directory.Exists(path); n++)
            path = Path.Combine(dir, $"{stem}-{n}{ext}");
        return path;
    }
}
