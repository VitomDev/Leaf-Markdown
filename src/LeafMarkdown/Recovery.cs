using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeafMarkdown;

// A copy of a document's unsaved changes, so a crash, a power cut or a killed process doesn't lose them.
internal sealed record Draft(string Key, string? Path, string Text, DateTime Time);

// Unsaved changes are kept in %LOCALAPPDATA%\LeafMarkdown\Recovery while a document is dirty, one
// JSON file per document: {"path", "time", "pid", "started", "text"}. The file is deleted once the
// changes are saved or dropped, so whatever is left there was lost by a window that didn't close
// normally. A draft whose window is still open (same process id and start time) belongs to that
// window and is left alone.
internal sealed partial class Recovery(string folder)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    public static Recovery Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeafMarkdown", "Recovery"));

    public readonly record struct Owner(int Id, long Started);

    public static Owner Self { get; } = new(Environment.ProcessId, StartTicks(Process.GetCurrentProcess()));

    // Keys: "f-" + a hash of the file's path, or "u-" + random for an untitled document.
    public static string KeyFor(string path) =>
        "f-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..20].ToLowerInvariant();

    public static string NewUntitledKey() => "u-" + Guid.NewGuid().ToString("N")[..20];

    public static bool IsKey(string? key) => key != null && KeyPattern().IsMatch(key);

    [GeneratedRegex("^[fu]-[0-9a-f]{20}$")]
    private static partial Regex KeyPattern();

    private string FileFor(string key) => Path.Combine(folder, key + ".json");

    public void Save(string key, string? path, string text, Owner? owner = null, DateTime? time = null)
    {
        if (!IsKey(key)) return;
        var who = owner ?? Self;
        Directory.CreateDirectory(folder);
        string target = FileFor(key);
        string temp = target + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            if (path == null) w.WriteNull("path"); else w.WriteString("path", path);
            w.WriteString("time", time ?? DateTime.UtcNow);
            w.WriteNumber("pid", who.Id);
            w.WriteNumber("started", who.Started);
            w.WriteString("text", text);
            w.WriteEndObject();
        }
        File.Move(temp, target, overwrite: true);
    }

    public void Delete(string key)
    {
        if (!IsKey(key)) return;
        try { File.Delete(FileFor(key)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // The document was renamed: its draft, if it has one, goes with it. A draft already kept for the
    // new name belongs to a file that is gone, and stays as an untitled document's.
    public void Move(string oldPath, string newPath, Func<Owner, bool>? isAlive = null)
    {
        string from = KeyFor(oldPath), to = KeyFor(newPath);
        if (Find(from, isAlive) is not { } draft) return;
        if (from != to && Find(to, isAlive) is { } other) Save(NewUntitledKey(), null, other.Text, time: other.Time);
        Save(to, newPath, draft.Text, time: draft.Time);
        if (from != to) Delete(from);
    }

    // The draft for key, unless another open window is still working on it.
    public Draft? Find(string key, Func<Owner, bool>? isAlive = null) =>
        IsKey(key) ? Read(FileFor(key), isAlive ?? IsAlive) : null;

    // Every draft no open window owns, newest first. Drafts older than MaxAge are deleted.
    public IReadOnlyList<Draft> List(Func<Owner, bool>? isAlive = null)
    {
        var drafts = new List<Draft>();
        if (!Directory.Exists(folder)) return drafts;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(folder, "*.json").ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return drafts; }

        foreach (string file in files)
        {
            if (!IsKey(Path.GetFileNameWithoutExtension(file))) continue;
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > MaxAge) { File.Delete(file); continue; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (Read(file, isAlive ?? IsAlive) is { } draft) drafts.Add(draft);
        }
        drafts.Sort((a, b) => b.Time.CompareTo(a.Time));
        return drafts;
    }

    private static Draft? Read(string file, Func<Owner, bool> isAlive)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > DocumentFile.MaxFileSize * 2) return null;
            using var json = JsonDocument.Parse(File.ReadAllBytes(file));
            var root = json.RootElement;
            var owner = new Owner(root.GetProperty("pid").GetInt32(), root.GetProperty("started").GetInt64());
            if (owner != Self && isAlive(owner)) return null;
            string? path = root.GetProperty("path").ValueKind == JsonValueKind.String ? root.GetProperty("path").GetString() : null;
            return new Draft(Path.GetFileNameWithoutExtension(file), path,
                root.GetProperty("text").GetString() ?? "", root.GetProperty("time").GetDateTime());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                   or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static bool IsAlive(Owner owner)
    {
        try
        {
            using var process = Process.GetProcessById(owner.Id);
            return StartTicks(process) == owner.Started;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static long StartTicks(Process process)
    {
        try { return process.StartTime.ToUniversalTime().Ticks; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return 0; }
    }
}
