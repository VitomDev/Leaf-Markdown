using System.Text;

namespace LeafMarkdown;

internal enum TextEncodingKind { Utf8, Utf8Bom, Utf16Le, Utf16Be, Windows1252 }

// How a document is stored on disk. Saving writes it back the same way, so editing a file
// in Leaf doesn't turn every line into a change in version control.
internal sealed record TextFormat(TextEncodingKind Encoding, string NewLine)
{
    public static readonly TextFormat Default = new(TextEncodingKind.Utf8, "\r\n");

    public string EncodingName => Encoding switch
    {
        TextEncodingKind.Utf8Bom => "UTF-8 with BOM",
        TextEncodingKind.Utf16Le => "UTF-16 LE",
        TextEncodingKind.Utf16Be => "UTF-16 BE",
        TextEncodingKind.Windows1252 => "Windows-1252",
        _ => "UTF-8",
    };

    public string NewLineName => NewLine == "\n" ? "LF" : "CRLF";

    public static TextEncodingKind? ParseEncoding(string? name) => name switch
    {
        "UTF-8" => TextEncodingKind.Utf8,
        "UTF-8 with BOM" => TextEncodingKind.Utf8Bom,
        "UTF-16 LE" => TextEncodingKind.Utf16Le,
        "UTF-16 BE" => TextEncodingKind.Utf16Be,
        "Windows-1252" => TextEncodingKind.Windows1252,
        _ => null,
    };
}

internal readonly record struct LoadedText(string Text, TextFormat Format);

internal static class DocumentFile
{
    public const long MaxFileSize = 64L * 1024 * 1024;

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Utf16LeBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BeBom = [0xFE, 0xFF];

    // Shared read, so other editors can keep saving while the file is open.
    public static LoadedText Read(string path)
    {
        byte[] bytes;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (fs.Length > MaxFileSize)
                throw new IOException("The file is too large to open (over 64 MB).");
            using var ms = new MemoryStream((int)fs.Length);
            fs.CopyTo(ms);
            bytes = ms.ToArray();
        }
        return Decode(bytes);
    }

    // Encoding: BOM if present, else UTF-8, falling back to Windows-1252 for legacy files that aren't valid UTF-8.
    public static LoadedText Decode(ReadOnlySpan<byte> bytes)
    {
        string text;
        TextEncodingKind kind;
        if (bytes.StartsWith(Utf8Bom)) { text = Encoding.UTF8.GetString(bytes[3..]); kind = TextEncodingKind.Utf8Bom; }
        else if (bytes.StartsWith(Utf16LeBom)) { text = Encoding.Unicode.GetString(bytes[2..]); kind = TextEncodingKind.Utf16Le; }
        else if (bytes.StartsWith(Utf16BeBom)) { text = Encoding.BigEndianUnicode.GetString(bytes[2..]); kind = TextEncodingKind.Utf16Be; }
        else
        {
            try
            {
                text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
                kind = TextEncodingKind.Utf8;
            }
            catch (DecoderFallbackException)
            {
                text = Windows1252().GetString(bytes);
                kind = TextEncodingKind.Windows1252;
            }
        }
        return new LoadedText(text, new TextFormat(kind, DetectNewLine(text) ?? TextFormat.Default.NewLine));
    }

    // The first line break decides; a file without any keeps the default.
    public static string? DetectNewLine(string text)
    {
        int i = text.IndexOf('\n');
        if (i < 0) return null;
        return i > 0 && text[i - 1] == '\r' ? "\r\n" : "\n";
    }

    // Any mix of CRLF, CR and LF becomes newLine.
    public static string NormalizeNewLines(string text, string newLine)
    {
        var sb = new StringBuilder(text.Length + text.Length / 32);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                sb.Append(newLine);
            }
            else if (c == '\n') sb.Append(newLine);
            else sb.Append(c);
        }
        return sb.ToString();
    }

    // Returns the bytes and the format actually used: text that Windows-1252 can't hold is saved as UTF-8.
    public static byte[] Encode(string text, TextFormat format, out TextFormat used)
    {
        string body = NormalizeNewLines(text, format.NewLine);
        used = format;
        switch (format.Encoding)
        {
            case TextEncodingKind.Utf8Bom: return [.. Utf8Bom, .. Encoding.UTF8.GetBytes(body)];
            case TextEncodingKind.Utf16Le: return [.. Utf16LeBom, .. Encoding.Unicode.GetBytes(body)];
            case TextEncodingKind.Utf16Be: return [.. Utf16BeBom, .. Encoding.BigEndianUnicode.GetBytes(body)];
            case TextEncodingKind.Windows1252:
                try
                {
                    RegisterCodePages();
                    return Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(body);
                }
                catch (EncoderFallbackException)
                {
                    used = format with { Encoding = TextEncodingKind.Utf8 };
                    return Encoding.UTF8.GetBytes(body);
                }
            default: return Encoding.UTF8.GetBytes(body);
        }
    }

    // Writes to a temporary file next to the target and then swaps it in, so a crash or a full disk
    // never leaves a half-written document. Falls back to writing in place where the swap isn't
    // possible (some network shares, or a file another program holds without delete sharing).
    public static TextFormat Write(string path, string text, TextFormat format)
    {
        byte[] bytes = Encode(text, format, out var used);
        string dir = Path.GetDirectoryName(path)!;
        string temp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".leaf-tmp");
        bool swapped = false;
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(temp, path, null, ignoreMetadataErrors: true);
                    swapped = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
            }
            else
            {
                File.Move(temp, path);
                swapped = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder may not allow creating files next to the document: write in place below.
        }
        finally
        {
            if (!swapped) try { File.Delete(temp); } catch { }
        }

        if (swapped) return used;

        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);
        }
        return used;
    }

    private static Encoding Windows1252()
    {
        RegisterCodePages();
        return Encoding.GetEncoding(1252);
    }

    private static void RegisterCodePages() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
}
