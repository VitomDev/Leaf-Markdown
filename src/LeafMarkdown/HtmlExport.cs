using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LeafMarkdown;

// A standalone .html copy of the rendered document: the same GitHub look (light or dark, following
// the reader's system), highlighted code, and local images embedded so the file works anywhere.
internal static partial class HtmlExport
{
    public const long MaxEmbeddedImage = 50L * 1024 * 1024;

    // The body is already sanitized; this makes the browser refuse scripts and plug-ins even if
    // something slipped through. Images from disk are never allowed: for a local page that would also
    // cover other computers' shared folders.
    private const string Csp =
        "default-src 'none'; script-src 'none'; object-src 'none'; style-src 'unsafe-inline'; " +
        "img-src data: https: http:; base-uri 'none'; form-action 'none'";

    // The page marks local images as src="leaf-local:<reference as written in the Markdown>".
    [GeneratedRegex("src=\"leaf-local:([^\"]*)\"")]
    private static partial Regex LocalImage();

    // leftOut gets the name of every image too big to embed: the page has only its description.
    public static string Build(string title, string bodyHtml, string? documentPath, ICollection<string>? leftOut = null)
    {
        string body = LocalImage().Replace(bodyHtml, m =>
        {
            string reference = LocalFiles.Clean(WebUtility.HtmlDecode(m.Groups[1].Value));
            string? file = LocalFiles.Resolve(reference, documentPath ?? @"C:\Untitled.md");
            // A network path must not reach the exported page either: opening it would connect to that server.
            if (file == null) return "src=\"\"";
            string? mime = documentPath == null ? null : LocalFiles.ImageMimeType(file);
            try
            {
                if (mime != null && new FileInfo(file).Length > MaxEmbeddedImage)
                {
                    string name = Path.GetFileName(file);
                    if (leftOut != null && !leftOut.Contains(name)) leftOut.Add(name);
                    return "src=\"\"";
                }
                if (mime != null)
                    return "src=\"data:" + mime + ";base64," + Convert.ToBase64String(File.ReadAllBytes(file)) + "\"";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return "src=\"" + WebUtility.HtmlEncode(reference) + "\"";
        });

        var sb = new StringBuilder(body.Length + 40_000);
        sb.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n")
          .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(Csp).Append("\">\n")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
          .Append("<meta name=\"color-scheme\" content=\"light dark\">\n")
          .Append("<meta name=\"generator\" content=\"Leaf Markdown\">\n")
          .Append("<title>").Append(WebUtility.HtmlEncode(title)).Append("</title>\n<style>\n")
          .Append(Asset("/github-markdown.css")).Append('\n')
          .Append("@media (prefers-color-scheme: light) {\n").Append(Asset("/hl-light.css")).Append("\n}\n")
          .Append("@media (prefers-color-scheme: dark) {\n").Append(Asset("/hl-dark.css")).Append("\n}\n")
          .Append(Asset("/export.css")).Append('\n')
          .Append("</style>\n</head>\n<body>\n<article class=\"markdown-body\">\n")
          .Append(body)
          .Append("\n</article>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static string Asset(string path) =>
        WebAssets.Get(path) is { } a ? Encoding.UTF8.GetString(a.Data) : "";
}
