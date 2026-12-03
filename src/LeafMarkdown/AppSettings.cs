using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LeafMarkdown;

// Settings live in HKCU\Software\LeafMarkdown\Settings (listed in vitool.json, so Vitool Box backs them up).
// The page owns its UI preferences as one JSON value; the host only stores it.
internal static class AppSettings
{
    public const string KeyPath = @"Software\LeafMarkdown\Settings";
    private const int MaxRecent = 12;
    private const int MaxUiJson = 16 * 1024;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHAddToRecentDocs(uint flags, string path);

    public static string? UiJson
    {
        get => Read("Ui") as string;
        set { if (value != null && value.Length <= MaxUiJson) Write("Ui", value, RegistryValueKind.String); }
    }

    public static IReadOnlyList<string> RecentFiles =>
        Read("Recent") is string[] items ? items.Where(p => p.Length > 0).Take(MaxRecent).ToArray() : [];

    public static void AddRecent(string path)
    {
        var list = RecentFiles.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).Prepend(path).Take(MaxRecent).ToArray();
        Write("Recent", list, RegistryValueKind.MultiString);
        // Also shows the file in the taskbar jump list (Leaf is registered for .md files).
        try { SHAddToRecentDocs(3 /* SHARD_PATHW */, path); } catch { }
    }

    public static void RemoveRecent(string path) =>
        Write("Recent", RecentFiles.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToArray(), RegistryValueKind.MultiString);

    public static void ClearRecent() => Write("Recent", Array.Empty<string>(), RegistryValueKind.MultiString);

    // "x,y,width,height,maximized" in device pixels.
    public static (Rectangle Bounds, bool Maximized)? Window
    {
        get
        {
            if (Read("Window") is not string s) return null;
            var p = s.Split(',');
            if (p.Length != 5 || !int.TryParse(p[0], out int x) || !int.TryParse(p[1], out int y) ||
                !int.TryParse(p[2], out int w) || !int.TryParse(p[3], out int h)) return null;
            return (new Rectangle(x, y, w, h), p[4] == "1");
        }
        set
        {
            if (value is { } v)
                Write("Window", $"{v.Bounds.X},{v.Bounds.Y},{v.Bounds.Width},{v.Bounds.Height},{(v.Maximized ? 1 : 0)}", RegistryValueKind.String);
        }
    }

    private static object? Read(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static void Write(string name, object value, RegistryValueKind kind)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue(name, value, kind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }
}
