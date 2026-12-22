// Tests for Leaf's logic: no window, no WebView2. Run with:
//   dotnet run --project tests\LeafMarkdownTests.csproj
using System.Text;
using System.Text.Json;
using LeafMarkdown;

var tests = new List<(string Name, Action Body)>();
void Test(string name, Action body) => tests.Add((name, body));

static void Check(bool condition, string what)
{
    if (!condition)
        throw new Exception(what);
}

static void Equal<T>(T expected, T actual, string what)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"{what}: expected <{expected}>, got <{actual}>");
}

// A fresh folder under %TEMP%, deleted when the test ends.
static void InTempDir(Action<string> body)
{
    string dir = Path.Combine(Path.GetTempPath(), "leaf-tests-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(dir);
    try { body(dir); }
    finally { Directory.Delete(dir, recursive: true); }
}

// ---------- Reading files ----------

Test("Decode detects BOMs and plain UTF-8", () =>
{
    Equal(TextEncodingKind.Utf8, DocumentFile.Decode("héllo"u8).Format.Encoding, "plain");
    var bom = DocumentFile.Decode([0xEF, 0xBB, 0xBF, .. "a"u8]);
    Equal(TextEncodingKind.Utf8Bom, bom.Format.Encoding, "utf-8 bom");
    Equal("a", bom.Text, "bom stripped");
    var le = DocumentFile.Decode([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("ñ")]);
    Equal(TextEncodingKind.Utf16Le, le.Format.Encoding, "utf-16 le");
    Equal("ñ", le.Text, "utf-16 text");
    var be = DocumentFile.Decode([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("ü")]);
    Equal(TextEncodingKind.Utf16Be, be.Format.Encoding, "utf-16 be");
});

Test("Decode falls back to Windows-1252 for invalid UTF-8", () =>
{
    var r = DocumentFile.Decode([0x63, 0x61, 0x66, 0xE9]); // "café" in Windows-1252
    Equal(TextEncodingKind.Windows1252, r.Format.Encoding, "encoding");
    Equal("café", r.Text, "text");
});

Test("DetectNewLine uses the first line break", () =>
{
    Equal("\r\n", DocumentFile.DetectNewLine("a\r\nb\nc"), "crlf first");
    Equal("\n", DocumentFile.DetectNewLine("a\nb\r\nc"), "lf first");
    Equal(null, DocumentFile.DetectNewLine("one line"), "none");
    Equal("\r\n", DocumentFile.Decode("one line"u8).Format.NewLine, "default for single line");
});

// ---------- Writing files ----------

Test("Encode normalizes any mix of line breaks to the document's", () =>
{
    var crlf = DocumentFile.Encode("a\nb\r\nc\rd", new TextFormat(TextEncodingKind.Utf8, "\r\n"), out _);
    Equal("a\r\nb\r\nc\r\nd", Encoding.UTF8.GetString(crlf), "crlf");
    var lf = DocumentFile.Encode("a\r\nb", new TextFormat(TextEncodingKind.Utf8, "\n"), out _);
    Equal("a\nb", Encoding.UTF8.GetString(lf), "lf");
});

Test("Encode writes the BOM back and round-trips every encoding", () =>
{
    foreach (var kind in Enum.GetValues<TextEncodingKind>())
    {
        var format = new TextFormat(kind, "\n");
        var bytes = DocumentFile.Encode("Leaf é\nline", format, out var used);
        Equal(kind, used.Encoding, $"{kind} kept");
        var back = DocumentFile.Decode(bytes);
        Equal(kind, back.Format.Encoding, $"{kind} detected");
        Equal("Leaf é\nline", back.Text, $"{kind} text");
    }
});

Test("Encode saves as UTF-8 when Windows-1252 can't hold the text", () =>
{
    var bytes = DocumentFile.Encode("emoji 😀", new TextFormat(TextEncodingKind.Windows1252, "\n"), out var used);
    Equal(TextEncodingKind.Utf8, used.Encoding, "switched");
    Equal("emoji 😀", Encoding.UTF8.GetString(bytes), "text");
});

Test("Write replaces the file in place and leaves no temporary files", () => InTempDir(dir =>
{
    string path = Path.Combine(dir, "doc.md");
    File.WriteAllText(path, "old");
    var format = new TextFormat(TextEncodingKind.Utf8Bom, "\r\n");
    var used = DocumentFile.Write(path, "new\ntext", format);
    Equal(format, used, "format");
    Equal("new\r\ntext", DocumentFile.Read(path).Text, "content");
    Check(File.ReadAllBytes(path).AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "bom written");
    Equal(1, Directory.GetFiles(dir).Length, "only the document is left");
}));

Test("Write creates a new file", () => InTempDir(dir =>
{
    string path = Path.Combine(dir, "new.md");
    DocumentFile.Write(path, "# Hi", TextFormat.Default);
    Equal("# Hi", File.ReadAllText(path), "content");
}));

Test("Write works on a file another program has open for reading", () => InTempDir(dir =>
{
    string path = Path.Combine(dir, "open.md");
    File.WriteAllText(path, "before");
    using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        DocumentFile.Write(path, "after", TextFormat.Default);
    Equal("after", File.ReadAllText(path), "content");
    Equal(1, Directory.GetFiles(dir).Length, "no temp file left");
}));

Test("Write on a full disk reports it and leaves the document as it was", () => InTempDir(dir =>
{
    string path = Path.Combine(dir, "doc.md");
    File.WriteAllText(path, "precious");
    var full = new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
    try
    {
        DocumentFile.Write(path, "new text", TextFormat.Default, (fs, bytes) => { fs.Write(bytes.AsSpan(0, 3)); throw full; });
        throw new Exception("no exception");
    }
    catch (IOException ex) { Check(ex == full, ex.Message); }
    Equal("precious", File.ReadAllText(path), "content");
    Equal(1, Directory.GetFiles(dir).Length, "no temp file left");
    Check(DocumentFile.IsDiskFull(full) && !DocumentFile.IsDiskFull(new UnauthorizedAccessException()), "IsDiskFull");
}));

Test("Write falls back to writing in place when the file can't be swapped", () => InTempDir(dir =>
{
    string path = Path.Combine(dir, "doc.md");
    foreach (string text in new[] { "much longer than before", "short" })
    {
        if (!File.Exists(path)) File.WriteAllText(path, "before");
        // Open without delete sharing, so File.Replace fails.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            DocumentFile.Write(path, text, TextFormat.Default);
        Equal(text, File.ReadAllText(path), "content");
        DocumentFile.WriteInPlace(path, Encoding.UTF8.GetBytes(text + "!"));
        Equal(text + "!", File.ReadAllText(path), "in place");
    }
    Equal(1, Directory.GetFiles(dir).Length, "no temp file left");
}));

Test("Read refuses files over 64 MB", () => InTempDir(dir =>
{
    string path = Path.Combine(dir, "big.md");
    using (var fs = new FileStream(path, FileMode.Create)) fs.SetLength(DocumentFile.MaxFileSize + 1);
    try { DocumentFile.Read(path); throw new Exception("no exception"); }
    catch (IOException ex) { Check(ex.Message.Contains("too large"), ex.Message); }
}));

// ---------- Rendering ----------

Test("ToHtml marks blocks with their source line", () =>
{
    string html = MarkdownRenderer.ToHtml("# Title\n\nText\n\n- a\n- b\n");
    Check(html.Contains("<h1 id=\"title\" data-line=\"0\">"), html);
    Check(html.Contains("<p data-line=\"2\">"), html);
    Check(html.Contains("<li data-line=\"5\">"), html);
});

Test("ToHtml keeps GitHub features: tasks, tables, alerts, footnotes", () =>
{
    string html = MarkdownRenderer.ToHtml("- [x] done\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n> [!NOTE]\n> Hi\n\nText[^1]\n\n[^1]: Foot\n");
    Check(html.Contains("task-list-item"), "task list");
    Check(html.Contains("<table"), "table");
    Check(html.Contains("markdown-alert-note"), "alert");
    Check(html.Contains("footnotes"), "footnotes");
});

Test("ToHtml hides YAML front matter", () =>
{
    string html = MarkdownRenderer.ToHtml("---\ntitle: secret\n---\n\n# Doc\n");
    Check(!html.Contains("secret"), html);
});

Test("Render shows the source of a document Markdig can't handle", () =>
{
    var ok = MarkdownRenderer.Render("# Hi");
    Check(!ok.PlainText && ok.Html.Contains("<h1"), ok.Html);
    foreach (string bad in new[] { new string('>', 200) + " <b>x</b> & y", string.Concat(Enumerable.Repeat("- ", 200)) + "<b>x</b>" })
    {
        var plain = MarkdownRenderer.Render(bad);
        Check(plain.PlainText, "plain text");
        Check(plain.Html.StartsWith("<pre data-line=\"0\">") && plain.Html.Contains("&lt;b&gt;x&lt;/b&gt;") && !plain.Html.Contains("<b>"), "escaped");
    }
});

// ---------- Tables ----------

Test("Format aligns a table and keeps the column alignment", () =>
{
    string? t = TableFormatter.Format(["|a|bb|c|", "|:-|-:|:-:|", "|ccc|d|e|"]);
    Equal("| a   |  bb |   c   |\n| :-- | --: | :---: |\n| ccc |   d |   e   |", t, "table");
});

Test("Format accepts rows without outer pipes and pads short rows", () =>
{
    string? t = TableFormatter.Format(["a | b", "--- | ---", "1"]);
    Equal("| a   | b   |\n| --- | --- |\n| 1   |     |", t, "table");
});

Test("Format leaves escaped pipes and pipes in code alone", () =>
{
    string? t = TableFormatter.Format(["| x | y |", "|---|---|", "| a \\| b | `c|d` |"]);
    Equal("| x      | y     |\n| ------ | ----- |\n| a \\| b | `c|d` |", t, "table");
});

Test("Format never drops cells after an unclosed backtick", () =>
{
    Equal("| x   | y   |\n| --- | --- |\n| a ` | b   |", TableFormatter.Format(["| x | y |", "|---|---|", "| a ` | b |"]), "one backtick");
    Equal("| x      | y   |\n| ------ | --- |\n| `` a ` | b   |", TableFormatter.Format(["x | y", "---|---", "`` a ` | b"]), "runs of different length");
    Equal("| x        | y   |\n| -------- | --- |\n| ``a`\\|`` | b   |", TableFormatter.Format(["| x | y |", "|---|---|", "| ``a`\\|`` | b |"]), "closed span");
    Equal("| x      | y   |\n| ------ | --- |\n| `a\\|b` | c   |", TableFormatter.Format(["| x | y |", "|---|---|", "| `a\\|b` | c |"]), "escaped pipe in code");
    Equal("| x   | y   |\n| --- | --- |\n| a   | b\\\\ |", TableFormatter.Format(["| x | y |", "|---|---|", "| a | b\\\\|"]), "escaped backslash before the last pipe");
});

Test("Format counts wide characters twice and keeps indentation", () =>
{
    string? t = TableFormatter.Format(["  | 中文 | a |", "  |---|---|"]);
    Equal("  | 中文 | a   |\n  | ---- | --- |", t, "table");
});

Test("Format rejects text that isn't a table", () =>
{
    Equal(null, TableFormatter.Format(["just | text", "more text"]), "no delimiter row");
    Equal(null, TableFormatter.Format(["| a |"]), "one line");
    Equal(null, TableFormatter.Format(["| a |", "| :x: |"]), "bad delimiter");
});

// ---------- Attachments ----------

Test("RelativeLink uses forward slashes and escapes spaces and parentheses", () =>
{
    Equal("assets/my%20pic%281%29.png", Attachments.RelativeLink(@"C:\notes\doc.md", @"C:\notes\assets\my pic(1).png"), "nested");
    Equal("../img/a.png", Attachments.RelativeLink(@"C:\notes\sub\doc.md", @"C:\notes\img\a.png"), "parent");
    Equal("file:///D:/pics/a.png", Attachments.RelativeLink(@"C:\notes\doc.md", @"D:\pics\a.png"), "other drive");
});

Test("RelativeLink escapes # and ? so the link resolves back to the same file", () =>
{
    const string doc = @"C:\notes\doc.md";
    Equal("assets/C%23%20100%25.png", Attachments.RelativeLink(doc, @"C:\notes\assets\C# 100%.png"), "relative");
    Equal("a%3Fb.png", Attachments.RelativeLink(doc, @"C:\notes\a?b.png"), "question mark");
    foreach (string file in new[] { @"C:\notes\assets\C# 100%.png", @"C:\img #1\a.png", @"D:\pics\a #1 100%.png" })
        Equal(file, LocalFiles.Resolve(Attachments.RelativeLink(doc, file), doc), "round trip");
});

Test("SavePasted writes into assets with a unique name", () => InTempDir(dir =>
{
    string doc = Path.Combine(dir, "doc.md");
    var when = new DateTime(2026, 12, 3, 10, 45, 12);
    Equal("![](assets/image-20261203-104512.png)", Attachments.SavePasted(doc, [1, 2, 3], "image/png", when), "first");
    Equal("![](assets/image-20261203-104512-2.png)", Attachments.SavePasted(doc, [4], "image/png", when), "second");
    Equal(3, File.ReadAllBytes(Path.Combine(dir, "assets", "image-20261203-104512.png")).Length, "bytes");
}));

Test("Dropped images outside the document's folder are copied to assets", () => InTempDir(dir =>
{
    string notes = Directory.CreateDirectory(Path.Combine(dir, "notes")).FullName;
    string doc = Path.Combine(notes, "doc.md");
    string inside = Path.Combine(notes, "in.png");
    string outside = Path.Combine(dir, "out.png");
    File.WriteAllBytes(inside, [1]);
    File.WriteAllBytes(outside, [2]);
    Equal("![in](in.png)", Attachments.ForDroppedFile(doc, inside), "linked in place");
    Equal("![out](assets/out.png)", Attachments.ForDroppedFile(doc, outside), "copied");
    Check(File.Exists(Path.Combine(notes, "assets", "out.png")), "copy exists");
    string other = Path.Combine(notes, "report.pdf");
    File.WriteAllBytes(other, [3]);
    Equal("[report.pdf](report.pdf)", Attachments.ForDroppedFile(doc, other), "other files become links");
}));

// ---------- Folder tree ----------

Test("NaturalCompare orders numbers by value", () =>
{
    var names = new List<string> { "ch10.md", "ch2.md", "Ch1.md", "appendix.md" };
    names.Sort(FolderListing.NaturalCompare);
    Equal("appendix.md,Ch1.md,ch2.md,ch10.md", string.Join(",", names), "order");
});

Test("List shows folders first, then Markdown files, and skips noise", () => InTempDir(dir =>
{
    Directory.CreateDirectory(Path.Combine(dir, "docs"));
    Directory.CreateDirectory(Path.Combine(dir, ".git"));
    Directory.CreateDirectory(Path.Combine(dir, "node_modules"));
    File.WriteAllText(Path.Combine(dir, "b.md"), "");
    File.WriteAllText(Path.Combine(dir, "a.markdown"), "");
    File.WriteAllText(Path.Combine(dir, "notes.txt"), "");
    File.WriteAllText(Path.Combine(dir, ".hidden.md"), "");
    var names = FolderListing.List(dir).Select(e => e.Name + (e.IsDirectory ? "/" : ""));
    Equal("docs/,a.markdown,b.md", string.Join(",", names), "entries");
}));

// ---------- Local paths ----------

Test("Resolve keeps network paths inside the document's folder only", () =>
{
    Equal(@"C:\notes\img\a.png", LocalFiles.Resolve("img/a.png", @"C:\notes\doc.md"), "relative");
    Equal(@"C:\notes\a b.png", LocalFiles.Resolve("a%20b.png", @"C:\notes\doc.md"), "escaped");
    Equal(null, LocalFiles.Resolve(@"\\evil\share\x.png", @"C:\notes\doc.md"), "foreign UNC");
    Equal(@"\\srv\share\img\x.png", LocalFiles.Resolve("img/x.png", @"\\srv\share\doc.md"), "UNC document");
    Equal(@"\\srv\share\notes\b.md", LocalFiles.Resolve(@"\\srv\share\notes\b.md", @"\\srv\share\notes\doc.md"), "UNC document, full path");
    Equal(null, LocalFiles.Resolve(@"\\evil\share\x.png", @"\\srv\share\doc.md"), "foreign UNC from a UNC document");
});

Test("Resolve rejects every other way to write a network path", () =>
{
    foreach (string doc in new[] { @"C:\notes\doc.md", @"\\srv\share\doc.md" })
        foreach (string reference in new[]
        {
            @"\%3F%3F\UNC\evil\share\x.png", @"\\%3F\UNC\evil\share\x.png",
            @"\\.\UNC\evil\share\x.png", "//evil/share/x.png", @"/\evil/share/x.png", "/\t/evil/share/x.png", "%5C%5Cevil%5Cshare%5Cx.png",
            "file://evil/share/x.png", "file:////evil/share/x.png", @"\\.\pipe\x.png", @"\%3F%3F\C:\x.png",
        })
            Equal(null, LocalFiles.Resolve(reference, doc), reference + " from " + doc);
    Equal(@"D:\pics\a.png", LocalFiles.Resolve(@"D:\pics\a.png", @"C:\notes\doc.md"), "another drive");
    Equal(@"C:\img\a.png", LocalFiles.Resolve("../img/a.png", @"C:\notes\doc.md"), "parent folder");
    Equal(@"D:\pics\a.png", LocalFiles.Resolve("file:///D:/pics/a.png", @"C:\notes\doc.md"), "file: URL");
});

// ---------- Export ----------

Test("HTML export embeds local images and keeps the GitHub styles", () => InTempDir(dir =>
{
    string doc = Path.Combine(dir, "doc.md");
    File.WriteAllBytes(Path.Combine(dir, "a.png"), [0x89, 0x50, 0x4E, 0x47]);
    string html = HtmlExport.Build("My <doc>", "<p><img src=\"leaf-local:a.png\" alt=\"x\"><img src=\"https://example.com/b.png\"></p>", doc);
    Check(html.Contains("<title>My &lt;doc&gt;</title>"), "title escaped");
    Check(html.Contains("src=\"data:image/png;base64,iVBORw==\""), "embedded");
    Check(html.Contains("src=\"https://example.com/b.png\""), "remote kept");
    Check(html.Contains(".markdown-body"), "styles inlined");
    Check(!html.Contains("leaf-local:"), "no internal references left");
}));

Test("HTML export keeps the reference of a missing image", () =>
{
    string html = HtmlExport.Build("t", "<img src=\"leaf-local:missing%20one.png\">", @"C:\nowhere\doc.md");
    Check(html.Contains("src=\"missing%20one.png\""), html[^200..]);
});

Test("HTML export forbids scripts and drops network image paths", () =>
{
    string html = HtmlExport.Build("t", "<img src=\"leaf-local:\\\\evil\\share\\x.png\"><img src=\"leaf-local:/&#9;/evil/share/x.png\"><img src=\"leaf-local:\\%3F%3F\\UNC\\evil\\share\\x.png\">", @"C:\nowhere\doc.md");
    int csp = html.IndexOf("http-equiv=\"Content-Security-Policy\"");
    Check(csp > 0 && csp < html.IndexOf("<title>") && csp < html.IndexOf("<style>"), "policy comes first");
    Check(html.Contains("script-src 'none'; object-src 'none'"), "scripts and plug-ins forbidden");
    Check(!html.Contains("evil"), html[^300..]);
    Check(html.Contains("img-src data: https: http:;"), "no images from disk");
    Check(HtmlExport.Build("t", "<img src=\"leaf-local:a.png\">", null).Contains("src=\"a.png\""), "untitled documents keep relative references");
});

Test("HTML export leaves out and names images too big to embed", () => InTempDir(dir =>
{
    using (var fs = new FileStream(Path.Combine(dir, "big.png"), FileMode.Create)) fs.SetLength(HtmlExport.MaxEmbeddedImage + 1);
    File.WriteAllBytes(Path.Combine(dir, "small.png"), [1]);
    var leftOut = new List<string>();
    string html = HtmlExport.Build("t", "<img src=\"leaf-local:big.png\" alt=\"b\"><img src=\"leaf-local:./big.png\"><img src=\"leaf-local:small.png\">", Path.Combine(dir, "doc.md"), leftOut);
    Equal("big.png", string.Join(",", leftOut), "named once");
    Check(html.Contains("img-src data: https: http:;") && !html.Contains("'self'"), "no images from disk");
    Check(html.Contains("<img src=\"\" alt=\"b\">") && !html.Contains("big.png") && html.Contains("data:image/png"), "left out");
}));

Test("A document too large to preview becomes a note", () =>
{
    // One quote mark is six characters of HTML, so the size of the document says little.
    string text = new string('"', 1000);
    Check(!MarkdownRenderer.Render(text).TooLarge, "fits");
    var note = MarkdownRenderer.Render(text, maxHtml: 2000);
    Check(note.TooLarge && !note.PlainText && note.Html.Contains("too large") && note.Html.Length < 500, "note");
    string deep = new string('>', 200) + " " + text;
    Check(MarkdownRenderer.Render(deep).PlainText, "plain text fits");
    note = MarkdownRenderer.Render(deep, maxHtml: 2000);
    Check(note.TooLarge && !note.PlainText, "plain text fallback too");
    Check(MarkdownRenderer.MaxHtml < 166_666_666, "fits in a message");
});

// ---------- Messages to the page ----------

Test("JsonMessage escapes text and embeds stored settings", () =>
{
    string json = new JsonMessage("doc").Str("text", "a\"b\n</script>").Bool("reset", true).Raw("settings", "{\"wrap\":false}").Raw("bad", "{oops").ToString();
    using var d = JsonDocument.Parse(json);
    var r = d.RootElement;
    Equal("doc", r.GetProperty("type").GetString(), "type");
    Equal("a\"b\n</script>", r.GetProperty("text").GetString(), "text");
    Equal(false, r.GetProperty("settings").GetProperty("wrap").GetBoolean(), "raw");
    Equal(JsonValueKind.Null, r.GetProperty("bad").ValueKind, "invalid raw becomes null");
});

Test("Emoji shortcodes become emoji, but not in code or smileys", () =>
{
    string html = MarkdownRenderer.ToHtml("Ship it :rocket: :)\n\n`:rocket:`\n");
    Check(html.Contains("Ship it 🚀 :)"), "shortcode replaced, smiley kept: " + html);
    Check(html.Contains("<code>:rocket:</code>"), "code span untouched: " + html);
});

// ---------- Unsaved changes recovery ----------

Test("Recovery keeps, finds and deletes a draft", () => InTempDir(dir =>
{
    var recovery = new Recovery(dir);
    string key = Recovery.NewKey();
    Check(Recovery.IsKey(key) && Recovery.IsKey("f-0123456789abcdef0123"), "keys are valid");
    Check(!Recovery.IsKey(@"..\evil") && !Recovery.IsKey("f-xyz"), "other names are not keys");

    recovery.Save(key, @"C:\Docs\Notes.md", "# Draft\n\nText ünïcode");
    var draft = recovery.Find(key, _ => false);
    Check(draft != null, "draft found");
    Equal(@"C:\Docs\Notes.md", draft!.Path, "path");
    Equal("# Draft\n\nText ünïcode", draft.Text, "text");
    Check(Math.Abs((DateTime.UtcNow - draft.Time.ToUniversalTime()).TotalMinutes) < 1, "time");
    Check(!File.Exists(Path.Combine(dir, key + ".json.tmp")), "no temp file left");

    recovery.Delete(key);
    Check(recovery.Find(key, _ => false) == null, "deleted");
}));

Test("Recovery skips drafts of windows that are still open", () => InTempDir(dir =>
{
    var recovery = new Recovery(dir);
    var other = new Recovery.Owner(4242, 1234);
    string open = Recovery.NewKey(), lost = Recovery.NewKey(), mine = Recovery.NewKey();
    recovery.Save(open, null, "still open", other);
    recovery.Save(lost, null, "lost", new Recovery.Owner(4243, 99));
    recovery.Save(mine, null, "this window");
    bool Alive(Recovery.Owner o) => o == other || o == Recovery.Self;

    Check(recovery.Find(open, Alive) == null, "an open window's draft is not offered");
    var list = recovery.List(Alive);
    Check(list.Any(d => d.Key == lost && d.Path == null), "a closed window's draft is listed");
    Check(list.Any(d => d.Key == mine), "this process's own drafts are listed");
    Check(list.All(d => d.Key != open), "the open window's draft is not listed");
}));

Test("Recovery finds every draft of a file, whichever window or version left it", () => InTempDir(dir =>
{
    var recovery = new Recovery(dir);
    var open = new Recovery.Owner(4242, 1234);
    bool Alive(Recovery.Owner o) => o == open;
    // As 2.0.1 wrote it: the key is a hash of the path.
    File.WriteAllText(Path.Combine(dir, "f-0123456789abcdef0123.json"),
        "{\"path\":\"C:\\\\Docs\\\\a.md\",\"time\":\"2026-11-01T10:00:00Z\",\"pid\":4243,\"started\":99,\"text\":\"from 2.0.1\"}");
    recovery.Save(Recovery.NewKey(), @"C:\docs\A.md", "newer", new Recovery.Owner(4244, 1));
    string live = Recovery.NewKey();
    recovery.Save(live, @"C:\Docs\a.md", "another window's", open);
    recovery.Save(Recovery.NewKey(), @"C:\Docs\b.md", "another file", new Recovery.Owner(4244, 1));

    Equal("newer,from 2.0.1", string.Join(",", recovery.FindFor(@"C:\Docs\a.md", Alive).Select(d => d.Text)), "newest first, even over 30 days old");
    recovery.Move(@"C:\Docs\a.md", @"C:\Docs\c.md", Alive);
    Equal("newer,from 2.0.1", string.Join(",", recovery.FindFor(@"C:\Docs\c.md", Alive).Select(d => d.Text)), "both follow a rename");
    recovery.Move(@"C:\Docs", @"C:\Notes", Alive);
    Equal(2, recovery.FindFor(@"C:\Notes\c.md", Alive).Count, "and a folder's");
    Equal(1, recovery.FindFor(@"C:\Notes\b.md", Alive).Count, "with its other files");
    Equal(2026, recovery.FindFor(@"C:\Notes\c.md", Alive)[1].Time.Year, "time");
    Equal(new Recovery.Owner(4243, 99), recovery.FindFor(@"C:\Notes\c.md", Alive)[1].Owner, "owner kept");
    Equal(@"C:\Docs\a.md", recovery.Find(live, _ => false)?.Path, "the open window's is left alone");
}));

Test("Recovery doesn't give a renamed file what was left of an earlier one with that name", () => InTempDir(dir =>
{
    var recovery = new Recovery(dir);
    Recovery.Owner open = new(4242, 1234), gone = new(4243, 99);
    bool Alive(Recovery.Owner o) => o == open;
    var time = DateTime.UtcNow.AddHours(-1);
    string left = Recovery.NewKey(), inside = Recovery.NewKey(), live = Recovery.NewKey(), own = Recovery.NewKey();
    recovery.Save(left, @"C:\Docs\Target.md", "left", gone, time);
    recovery.Save(live, @"C:\Docs\target.md", "another window's", open);
    recovery.Save(own, @"C:\Docs\target.md", "this window's");
    recovery.Save(Recovery.NewKey(), @"C:\Docs\a.md", "of a.md", gone);

    recovery.Move(@"C:\Docs\a.md", @"C:\Docs\target.md", Alive);
    Equal("of a.md,this window's", string.Join(",", recovery.FindFor(@"C:\Docs\target.md", Alive).Select(d => d.Text).Order()), "only its own");
    var draft = recovery.List(Alive).Single(d => d.Key == left);
    Check(draft.Path == null && draft.Text == "left" && draft.Owner == gone && draft.Time.ToUniversalTime() == time, "still offered, as untitled");
    Equal(@"C:\Docs\target.md", recovery.Find(live, _ => false)?.Path, "the open window's is left alone");

    recovery.Save(inside, @"C:\New\x.md", "inside", gone);
    recovery.Move(@"C:\Docs", @"C:\New", Alive);
    Check(recovery.Find(inside, Alive) is { Path: null }, "a folder's too");
    recovery.Move(@"C:\New", @"C:\NEW", Alive);
    Equal(2, recovery.FindFor(@"C:\new\target.md", Alive).Count, "a change of case keeps them");
}));

Test("Recovery deletes old drafts and ignores broken files", () => InTempDir(dir =>
{
    var recovery = new Recovery(dir);
    string old = Recovery.NewKey();
    var gone = new Recovery.Owner(4243, 99);
    recovery.Save(old, null, "old", gone, DateTime.UtcNow - Recovery.MaxAge - TimeSpan.FromDays(1));
    Equal(0, recovery.List(o => o == gone).Count, "an open window's");
    Check(File.Exists(Path.Combine(dir, old + ".json")), "is never deleted, however old");
    string broken = Recovery.NewKey();
    File.WriteAllText(Path.Combine(dir, broken + ".json"), "{ not json");

    Equal(0, recovery.List(_ => false).Count, "nothing listed");
    Check(!File.Exists(Path.Combine(dir, old + ".json")), "old draft deleted");
}));

// ---------- Runner ----------

var failed = 0;
foreach (var (name, body) in tests)
{
    try
    {
        body();
        Console.WriteLine($"  ok    {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"  FAIL  {name}: {ex.Message}");
    }
}

Console.WriteLine(failed == 0 ? $"All {tests.Count} tests passed." : $"{failed} of {tests.Count} tests failed.");
return failed == 0 ? 0 : 1;
