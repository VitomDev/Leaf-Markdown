using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeafMarkdown;

// A copy of a document's unsaved changes, so a crash, a power cut or a killed process doesn't lose them.
internal sealed record Draft(string Key, string? Path, string Text, DateTime Time, Recovery.Owner Owner);

// Unsaved changes are kept in %LOCALAPPDATA%\LeafMarkdown\Recovery while a document is dirty, one
// JSON file per window and document: {"path", "time", "pid", "started", "text"}. The file is deleted
// once the changes are saved or dropped, so whatever is left there was lost by a window that didn't
// close normally. A draft whose window is still open (same process id and start time) belongs to that
// window and is left alone. A window never writes over a draft it didn't create.
internal sealed partial class Recovery(string folder)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    // JSON writes some characters as six bytes (\u003C), so a draft can be much bigger than its document.
    private const long MaxDraftSize = DocumentFile.MaxFileSize * 8;

    public static Recovery Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeafMarkdown", "Recovery"));

    public readonly record struct Owner(int Id, long Started);

    public static Owner Self { get; } = new(Environment.ProcessId, StartTicks(Process.GetCurrentProcess()));

    // Keys are "u-" + random. Up to 2.0.1 a saved file's was "f-" + a hash of its path, shared by every
    // window with that file open; those drafts are still found, by the path inside.
    public static string NewKey() => "u-" + Guid.NewGuid().ToString("N")[..20];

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

    // A file, or a folder with files in it, was renamed: the drafts for them follow. What was left of
    // an earlier file with the new name isn't about this one: it loses its path, so it's offered as an
    // untitled document. Those of other open windows are left alone.
    public void Move(string oldPath, string newPath, Func<Owner, bool>? isAlive = null)
    {
        var drafts = ReadAll(isAlive);
        if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
            foreach (var draft in drafts)
                if (draft.Owner != Self && IsAtOrIn(draft.Path, newPath)) Save(draft.Key, null, draft.Text, draft.Owner, draft.Time);
        foreach (var draft in drafts)
            if (IsAtOrIn(draft.Path, oldPath)) Save(draft.Key, newPath + draft.Path![oldPath.Length..], draft.Text, draft.Owner, draft.Time);
    }

    private static bool IsAtOrIn(string? path, string parent) => path != null &&
        (string.Equals(path, parent, StringComparison.OrdinalIgnoreCase) ||
         path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    // The drafts for a file that no other open window owns, newest first.
    public IReadOnlyList<Draft> FindFor(string path, Func<Owner, bool>? isAlive = null) =>
        ReadAll(isAlive).Where(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase)).ToList();

    // The draft for key, unless another open window is still working on it.
    public Draft? Find(string key, Func<Owner, bool>? isAlive = null) =>
        IsKey(key) ? Read(FileFor(key), isAlive ?? IsAlive) : null;

    // Every draft no other open window owns, newest first. Drafts older than MaxAge are deleted.
    public IReadOnlyList<Draft> List(Func<Owner, bool>? isAlive = null)
    {
        var drafts = new List<Draft>();
        foreach (var draft in ReadAll(isAlive))
        {
            if (draft.Owner != Self && DateTime.UtcNow - draft.Time.ToUniversalTime() > MaxAge) Delete(draft.Key);
            else drafts.Add(draft);
        }
        return drafts;
    }

    private List<Draft> ReadAll(Func<Owner, bool>? isAlive)
    {
        var drafts = new List<Draft>();
        if (!Directory.Exists(folder)) return drafts;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(folder, "*.json").ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return drafts; }

        foreach (string file in files)
            if (IsKey(Path.GetFileNameWithoutExtension(file)) && Read(file, isAlive ?? IsAlive) is { } draft) drafts.Add(draft);
        drafts.Sort((a, b) => b.Time.CompareTo(a.Time));
        return drafts;
    }

    private static Draft? Read(string file, Func<Owner, bool> isAlive)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > MaxDraftSize) return null;
            using var json = JsonDocument.Parse(File.ReadAllBytes(file));
            var root = json.RootElement;
            var owner = new Owner(root.GetProperty("pid").GetInt32(), root.GetProperty("started").GetInt64());
            if (owner != Self && isAlive(owner)) return null;
            string? path = root.GetProperty("path").ValueKind == JsonValueKind.String ? root.GetProperty("path").GetString() : null;
            return new Draft(Path.GetFileNameWithoutExtension(file), path,
                root.GetProperty("text").GetString() ?? "", root.GetProperty("time").GetDateTime(), owner);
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
