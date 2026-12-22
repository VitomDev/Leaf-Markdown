using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace LeafMarkdown;

// The window hosts one WebView2 page (Web/index.html) that draws the whole UI: toolbar, sidebar,
// editor and preview. This class owns everything outside the page: files on disk, Markdown
// rendering, native dialogs and app-wide shortcuts. They talk through JSON web messages.
internal sealed class MainForm : Form
{
    // Not .local: Windows resolves that TLD over mDNS, which delays every page load by ~2 s.
    private const string Origin = "https://leaf-markdown.example";
    private const string AppName = "Leaf Markdown";
    private const string MarkdownFilter =
        "Markdown (*.md;*.markdown)|*.md;*.markdown;*.mdown;*.mkd;*.mkdn;*.mdwn;*.mdtxt;*.mdtext|All files (*.*)|*.*";

    private const string Csp =
        "default-src 'none'; " +
        "script-src " + Origin + "/highlight.min.js " + Origin + "/app.js " + Origin + "/codemirror.min.js " + Origin + "/editor.js; " +
        "style-src " + Origin + " 'unsafe-inline'; " +
        "img-src " + Origin + " https: http: data:; " +
        "font-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private CoreWebView2Controller? _controller;
    private CoreWebView2? _web;
    private bool _pageReady;

    // The document. _path is null for an untitled one; _hasDocument is false on the start screen.
    private string? _path;
    private bool _hasDocument;
    private TextFormat _format = TextFormat.Default;
    private string? _diskText;   // last text read from or written to disk, line breaks normalized to \n
    private string? _lastText;   // latest editor text the page sent, to restore it if the page restarts
    private long _docId;         // changes with every "doc" message; the page's messages say which one they're about
    private bool _dirty;
    private bool _editing;
    private bool _closeConfirmed;
    private Action? _afterSave;
    private string? _pendingPath;
    private string? _lastExport;
    private string? _draftKey;   // where this document's unsaved changes are kept (see Recovery)

    private FileSystemWatcher? _watcher;
    private readonly System.Windows.Forms.Timer _reloadTimer = new() { Interval = 150 };
    private int _reloadRetries;

    public MainForm(string? path)
    {
        Text = AppName;
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        AllowDrop = true;
        RestoreWindow();

        _reloadTimer.Tick += (_, _) => { _reloadTimer.Stop(); OnDiskChanged(); };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        if (!string.IsNullOrWhiteSpace(path))
        {
            try { _pendingPath = Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
    }

    // ---- Window -------------------------------------------------------------------------------

    private void RestoreWindow()
    {
        float scale = DeviceDpi / 96f;
        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 900);
        Size = new Size(Math.Min((int)(1100 * scale), work.Width), Math.Min((int)(900 * scale), work.Height - 40));
        StartPosition = FormStartPosition.CenterScreen;

        if (AppSettings.Window is { } saved && saved.Bounds.Width >= 400 && saved.Bounds.Height >= 300 &&
            Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(saved.Bounds)))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = saved.Bounds;
            if (saved.Maximized) WindowState = FormWindowState.Maximized;
        }
    }

    private void SaveWindow()
    {
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        AppSettings.Window = (bounds, WindowState == FormWindowState.Maximized);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.Apply(this);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await InitWebViewAsync();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_controller == null) return;
        bool minimized = WindowState == FormWindowState.Minimized;
        _controller.IsVisible = !minimized;
        if (_web != null)
            _web.MemoryUsageTargetLevel = minimized ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        if (!minimized) _controller.Bounds = ClientRectangle;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        if (_pageReady) Post(new JsonMessage("focus"));
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_MOVE = 0x0003;
        base.WndProc(ref m);
        if (m.Msg == WM_MOVE) _controller?.NotifyParentWindowPositionChanged();
    }

    // Before the page loads, the form itself takes the drop.
    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) OpenFile(files[0]);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_dirty && !_closeConfirmed)
        {
            e.Cancel = true;
            BeginInvoke(() => RunAfterConfirm(() => { DiscardChanges(); _closeConfirmed = true; Close(); }));
            return;
        }
        SaveWindow();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _watcher?.Dispose();
            _reloadTimer.Dispose();
            _controller?.Close();
        }
        base.Dispose(disposing);
    }

    private void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category != Microsoft.Win32.UserPreferenceCategory.General || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            Theme.Apply(this);
            if (_controller != null) _controller.DefaultBackgroundColor = BackColor;
            if (_pageReady) Post(new JsonMessage("accent").Str("value", Theme.AccentColor()));
        });
    }

    private void UpdateTitle()
    {
        string name = !_hasDocument ? "" : _path == null ? "Untitled" : Path.GetFileName(_path);
        Text = name.Length == 0 ? AppName : (_dirty ? "• " : "") + name + " - " + AppName;
    }

    // ---- WebView ------------------------------------------------------------------------------

    private async Task InitWebViewAsync()
    {
        try
        {
            string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeafMarkdown");
            // Software rendering is plenty for text and saves ~70 MB (no GPU process memory).
            var options = new CoreWebView2EnvironmentOptions("--disable-gpu");
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir, options);
            _controller = await env.CreateCoreWebView2ControllerAsync(Handle);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this,
                "Microsoft Edge WebView2 Runtime was not found.\n\nDownload it from:\nhttps://developer.microsoft.com/microsoft-edge/webview2/",
                AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Leaf Markdown could not start:\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        _controller.DefaultBackgroundColor = BackColor;
        _controller.Bounds = ClientRectangle;
        _web = _controller.CoreWebView2;

        var s = _web.Settings;
        s.AreDevToolsEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = true;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsSwipeNavigationEnabled = false;

        _web.AddWebResourceRequestedFilter(Origin + "/*", CoreWebView2WebResourceContext.All);
        _web.WebResourceRequested += OnWebResourceRequested;
        _web.NavigationStarting += OnNavigationStarting;
        _web.NewWindowRequested += (_, e) => e.Handled = true;
        _web.DownloadStarting += (_, e) => e.Cancel = true;
        _web.PermissionRequested += OnPermissionRequested;
        _web.WebMessageReceived += OnWebMessageReceived;
        _web.ContextMenuRequested += OnContextMenuRequested;
        _web.ProcessFailed += OnProcessFailed;
        _controller.AcceleratorKeyPressed += OnAcceleratorKeyPressed;

        _web.Navigate(Origin + "/");
        _controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
    }

    // Only the page's own process or the whole browser take the page with them. The others (GPU,
    // network...) are restarted by WebView2, and reloading then would throw away the page's state.
    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (sender != _web) return;
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
        {
            _pageReady = false;
            _web!.Navigate(Origin + "/");
        }
        else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            // The control is dead too: OnPageReady puts the document in the new one.
            _pageReady = false;
            var old = _controller;
            _controller = null;
            _web = null;
            BeginInvoke(async () =>
            {
                try { old?.Close(); } catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
                if (!IsDisposed) await InitWebViewAsync();
            });
        }
    }

    // Reading the clipboard is how pasted images reach the editor; everything else is denied.
    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        bool ours = e.Uri.StartsWith(Origin + "/", StringComparison.Ordinal);
        e.State = ours && e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead
            ? CoreWebView2PermissionState.Allow
            : CoreWebView2PermissionState.Deny;
    }

    // Everything under Origin is served from here: the embedded page, and /local?p=...
    // for images referenced by the document (image files only).
    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = new Uri(e.Request.Uri);
        string path = uri.AbsolutePath;
        string headers = "X-Content-Type-Options: nosniff\r\nCache-Control: no-cache\r\n";

        if (path == "/local")
        {
            string? file = _path == null ? null : LocalFiles.Resolve(QueryValue(uri.Query, "p") ?? "", _path);
            string? mime = file == null ? null : LocalFiles.ImageMimeType(file);
            byte[]? data = null;
            if (mime != null)
            {
                try { data = File.ReadAllBytes(file!); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            e.Response = data == null
                ? _web!.Environment.CreateWebResourceResponse(null, 404, "Not Found", headers)
                : _web!.Environment.CreateWebResourceResponse(new MemoryStream(data), 200, "OK", headers + "Content-Type: " + mime);
            return;
        }

        var asset = WebAssets.Get(path == "/" ? "/index.html" : path);
        if (asset == null)
        {
            e.Response = _web!.Environment.CreateWebResourceResponse(null, 404, "Not Found", headers);
            return;
        }
        string extra = "Content-Type: " + asset.Value.Mime;
        if (asset.Value.Mime.StartsWith("text/html", StringComparison.Ordinal)) extra += "\r\nContent-Security-Policy: " + Csp;
        e.Response = _web!.Environment.CreateWebResourceResponse(new MemoryStream(asset.Value.Data), 200, "OK", headers + extra);
    }

    private static string? QueryValue(string query, string key)
    {
        foreach (var part in query.TrimStart('?').Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq > 0 && part[..eq] == key) return WebUtility.UrlDecode(part[(eq + 1)..]);
        }
        return null;
    }

    // Only the page itself may load. A file dropped where the page doesn't take it shows up here as a file: navigation.
    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (e.Uri == Origin + "/") return;
        e.Cancel = true;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.IsFile)
            BeginInvoke(() => OpenFile(uri.LocalPath));
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        // "spellcheck" items are the spelling suggestions for a misspelled word in the editor.
        string[] keep = ["spellcheck", "undo", "redo", "cut", "copy", "paste", "selectAll", "copyLinkLocation", "copyImage", "copyImageLocation"];
        var items = e.MenuItems;
        for (int i = items.Count - 1; i >= 0; i--)
            if (!keep.Contains(items[i].Name)) items.RemoveAt(i);
        // Drop separators left at the edges or doubled up.
        for (int i = items.Count - 1; i >= 0; i--)
        {
            bool sep = items[i].Kind == CoreWebView2ContextMenuItemKind.Separator;
            if (sep && (i == 0 || i == items.Count - 1 || items[i - 1].Kind == CoreWebView2ContextMenuItemKind.Separator)) items.RemoveAt(i);
        }
        if (items.Count == 0) e.Handled = true;
    }

    // App shortcuts are handled here, before the page or the browser sees them. Browser shortcuts
    // the page uses itself (Ctrl+F in the editor, Ctrl+D, Ctrl+H) still reach the page, but the
    // browser's own action for them is turned off.
    private void OnAcceleratorKeyPressed(object? sender, CoreWebView2AcceleratorKeyPressedEventArgs e)
    {
        if (e.KeyEventKind is not (CoreWebView2KeyEventKind.KeyDown or CoreWebView2KeyEventKind.SystemKeyDown)) return;
        var key = (Keys)e.VirtualKey;
        bool ctrl = (ModifierKeys & Keys.Control) != 0;
        bool shift = (ModifierKeys & Keys.Shift) != 0;
        bool alt = (ModifierKeys & Keys.Alt) != 0;

        Action? action = null;
        string? command = null;
        if (ctrl && !alt)
        {
            switch (key)
            {
                case Keys.O: if (shift) command = "toggleOutline"; else action = ShowOpenDialog; break;
                case Keys.N: action = shift ? () => StartNewWindow(null) : NewDocument; break;
                case Keys.S: action = () => RequestSave(shift); break;
                case Keys.W when !shift: action = Close; break;
                case Keys.P when !shift: command = "print"; break;
                case Keys.E: command = shift ? "toggleFiles" : "toggleEdit"; break;
            }
        }
        else if (!ctrl && !alt && !shift && key == Keys.F1) command = "shortcuts";

        // Every shortcut that would make the browser reload the page (losing its state) reloads the file.
        if (!alt && (key is Keys.F5 or Keys.BrowserRefresh || (ctrl && key == Keys.R)))
            action = () => ReloadFromDisk(ask: true);

        if (action != null || command != null)
        {
            e.Handled = true;
            if (action != null) BeginInvoke(action);
            else Post(new JsonMessage("command").Str("name", command));
            return;
        }

        bool findKey = (ctrl && key is Keys.F or Keys.G or Keys.H) || key == Keys.F3;
        if ((findKey && _editing) || (ctrl && key is Keys.D or Keys.H or Keys.J or Keys.T or Keys.U or Keys.L or Keys.K))
            e.IsBrowserAcceleratorKeyEnabled = false;
        else if (key is Keys.BrowserBack or Keys.BrowserForward or Keys.F7 || (alt && key is Keys.Left or Keys.Right))
            e.Handled = true;
    }

    // ---- Page messages -----------------------------------------------------------------------

    private void Post(JsonMessage message)
    {
        if (!_pageReady || _web == null) return;
        try { _web.PostWebMessageAsJson(message.ToString()); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { } // the browser just died: see OnProcessFailed
    }

    private void Toast(string text, bool error = false) =>
        Post(new JsonMessage("toast").Str("text", text).Bool("error", error));

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin + "/", StringComparison.Ordinal)) return;
        string? type = null;
        try
        {
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var m = json.RootElement;
            type = m.GetProperty("type").GetString();
            // Sent before the page got the document that's open now: its text must not end up in this one.
            if (type is "changed" or "dirty" or "backup" or "save" or "saveDone" or "format" && m.GetProperty("doc").GetInt64() != _docId)
            {
                if (type == "save") _afterSave = null;
                return;
            }
            switch (type)
            {
                case "ready": OnPageReady(); break;
                case "link": HandleLink(Str(m, "href") ?? ""); break;
                case "cmd": RunCommand(Str(m, "name") ?? "", Str(m, "path")); break;
                case "open": OpenFile(Str(m, "path") ?? ""); break;
                case "changed": OnTextChanged(Str(m, "text") ?? "", m.GetProperty("seq").GetInt64()); break;
                case "dirty": SetDirtyFromPage(m.GetProperty("value").GetBoolean()); break;
                case "backup": SaveDraft(Str(m, "text")); break;
                case "draft": OnDraftAction(Str(m, "action") ?? "", Str(m, "key")); break;
                case "mode": _editing = m.GetProperty("editing").GetBoolean(); break;
                case "save": OnSave(Str(m, "text") ?? "", m.GetProperty("saveAs").GetBoolean(), m.GetProperty("gen").GetInt64()); break;
                case "saveDone": OnSaveDone(); break;
                case "settings": AppSettings.UiJson = m.GetProperty("value").GetRawText(); break;
                case "list": ListFolder(Str(m, "dir") ?? "", m.GetProperty("req").GetInt64()); break;
                case "fs": FileOperation(Str(m, "op") ?? "", Str(m, "path") ?? "", Str(m, "name")); break;
                case "pasteImage": PasteImage(Str(m, "mime") ?? "", Str(m, "data") ?? ""); break;
                case "drop": OnDrop(e, Str(m, "target") == "editor"); break;
                case "formatTable": FormatTable(m); break;
                case "format": SetFormat(Str(m, "encoding"), Str(m, "eol")); break;
                case "exportHtml": ExportHtml(Str(m, "body") ?? "", Str(m, "title") ?? ""); break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            if (type != "save") return;
            _afterSave = null;
            MessageBox.Show(this, "Could not save the document.\n\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string? Str(JsonElement m, string name) =>
        m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private void OnPageReady()
    {
        _pageReady = true;
        _afterSave = null; // a page that went away won't answer it
        string version = Application.ProductVersion.Split('+')[0];
        Post(new JsonMessage("init")
            .Str("version", version)
            .Str("accent", Theme.AccentColor())
            .Raw("settings", AppSettings.UiJson));
        SendRecent();

        if (_pendingPath != null)
        {
            string p = _pendingPath;
            _pendingPath = null;
            LoadFile(p);
        }
        else if (_hasDocument)
        {
            // The page restarted (its process crashed): put back what was on screen, edits included.
            string text = _lastText ?? _diskText ?? "";
            SendDocument(text, MarkdownRenderer.Render(text), reset: true);
        }
        else
        {
            Post(new JsonMessage("empty"));
            SendDrafts();
        }
    }

    private void RunCommand(string name, string? path)
    {
        switch (name)
        {
            case "open": ShowOpenDialog(); break;
            case "openFolder": ShowFolderDialog(); break;
            case "new": NewDocument(); break;
            case "newWindow": StartNewWindow(path); break;
            case "save": RequestSave(false); break;
            case "saveAs": RequestSave(true); break;
            case "reload": ReloadFromDisk(ask: false); break;
            case "print": _web?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser); break;
            case "exportPdf": _ = ExportPdfAsync(); break;
            case "insertImage": InsertImageFromDialog(); break;
            case "reveal": Reveal(path ?? _path); break;
            case "openExport": if (_lastExport != null && path == _lastExport) ShellOpen(_lastExport); break;
            case "clearRecent": AppSettings.ClearRecent(); SendRecent(); break;
            case "close": Close(); break;
        }
    }

    // ---- Documents ---------------------------------------------------------------------------

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    // Runs action now, or after asking what to do with unsaved changes: Save runs it once the
    // save succeeds, Cancel does nothing. With Don't save the document is still dirty when action
    // runs: action calls DiscardChanges once nothing can go wrong, so the changes survive if, for
    // example, the other file can't be opened.
    private void RunAfterConfirm(Action action)
    {
        if (!_dirty) { action(); return; }

        string name = _path == null ? "Untitled" : Path.GetFileName(_path);
        var save = new TaskDialogButton("Save");
        var discard = new TaskDialogButton("Don't save");
        var page = new TaskDialogPage
        {
            Caption = AppName,
            Heading = $"Save changes to {name}?",
            Text = "Your changes will be lost if you don't save them.",
            Buttons = { save, discard, TaskDialogButton.Cancel },
            DefaultButton = save,
            Icon = TaskDialogIcon.Warning,
        };
        var result = TaskDialog.ShowDialog(this, page);
        if (result == save)
        {
            _afterSave = action;
            RequestSave(false);
        }
        else if (result == discard)
        {
            action();
        }
    }

    private void DiscardChanges()
    {
        if (!_dirty) return;
        _dirty = false;
        DropDraft();
    }

    private void OpenFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }

        if (Directory.Exists(full))
        {
            Post(new JsonMessage("folder").Str("path", full));
            return;
        }
        if (_hasDocument && _path != null && string.Equals(full, _path, StringComparison.OrdinalIgnoreCase) && !_dirty)
        {
            Post(new JsonMessage("revealed"));
            return;
        }
        RunAfterConfirm(() => LoadFile(full));
    }

    // restoreDraft: the user picked this file's unsaved changes on the start screen.
    private bool LoadFile(string path, bool restoreDraft = false)
    {
        LoadedText loaded;
        try
        {
            loaded = DocumentFile.Read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (ex is FileNotFoundException or DirectoryNotFoundException) { AppSettings.RemoveRecent(path); SendRecent(); }
            string reason = ex is FileNotFoundException or DirectoryNotFoundException ? "The file does not exist."
                : ex is UnauthorizedAccessException ? "You don't have permission to read the file." : ex.Message;
            Post(new JsonMessage("error").Str("name", Path.GetFileName(path)).Str("message", reason));
            return false;
        }

        // Nothing below can fail halfway: _path must never point to a file whose text the page isn't
        // showing, or saving would overwrite it with another document.
        var rendered = MarkdownRenderer.Render(loaded.Text);
        DiscardChanges();
        _path = path;
        _hasDocument = true;
        _format = loaded.Format;
        _diskText = Normalize(loaded.Text);
        _lastText = null;
        _draftKey = Recovery.KeyFor(path);
        _reloadRetries = 0;
        Watch(path);
        UpdateTitle();
        AppSettings.AddRecent(path);
        SendRecent();
        SendDocument(loaded.Text, rendered, reset: true);
        OfferDraft(restoreDraft);
        return true;
    }

    private void NewDocument() => RunAfterConfirm(() =>
    {
        DiscardChanges();
        _path = null;
        _hasDocument = true;
        _format = TextFormat.Default;
        _diskText = "";
        _lastText = null;
        _draftKey = Recovery.NewUntitledKey();
        Unwatch();
        UpdateTitle();
        SendDocument("", MarkdownRenderer.Render(""), reset: true);
    });

    private void SendDocument(string text, RenderedText rendered, bool reset)
    {
        Post(new JsonMessage("doc")
            .Num("id", ++_docId)
            .Bool("dirty", _dirty)
            .Str("path", _path)
            .Str("name", _path == null ? "Untitled" : Path.GetFileName(_path))
            .Str("dir", _path == null ? null : Path.GetDirectoryName(_path))
            .Str("text", text)
            .Str("html", rendered.Html)
            .Bool("plain", rendered.PlainText)
            .Str("encoding", _format.EncodingName)
            .Str("eol", _format.NewLineName)
            .Bool("reset", reset));
    }

    private void SendRecent() =>
        Post(new JsonMessage("recent").Array("items", AppSettings.RecentFiles, (w, p) =>
        {
            w.WriteStartObject();
            w.WriteString("path", p);
            w.WriteString("name", Path.GetFileName(p));
            w.WriteString("dir", Path.GetDirectoryName(p));
            w.WriteEndObject();
        }));

    private void OnTextChanged(string text, long seq)
    {
        _lastText = text;
        var rendered = MarkdownRenderer.Render(text);
        Post(new JsonMessage("render").Str("html", rendered.Html).Bool("plain", rendered.PlainText).Num("seq", seq));
    }

    private void ReloadFromDisk(bool ask)
    {
        if (_path == null) return;
        if (ask && _dirty)
        {
            var reload = new TaskDialogButton("Reload");
            var page = new TaskDialogPage
            {
                Caption = AppName,
                Heading = $"Reload {Path.GetFileName(_path)}?",
                Text = "Your unsaved changes will be lost.",
                Buttons = { reload, TaskDialogButton.Cancel },
                DefaultButton = TaskDialogButton.Cancel,
                Icon = TaskDialogIcon.Warning,
            };
            if (TaskDialog.ShowDialog(this, page) != reload) return;
        }

        try
        {
            var loaded = DocumentFile.Read(_path);
            var rendered = MarkdownRenderer.Render(loaded.Text);
            _format = loaded.Format;
            _diskText = Normalize(loaded.Text);
            _lastText = null;
            DiscardChanges();
            UpdateTitle();
            SendDocument(loaded.Text, rendered, reset: false);
            OfferDraft(restore: false); // still there if it was offered and not answered yet
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Toast("Could not reload: " + ex.Message, error: true);
        }
    }

    // ---- Unsaved changes recovery ----------------------------------------------------------
    // While the document is dirty the page sends its text every few seconds ("backup"); the copy is
    // dropped as soon as the changes are saved or thrown away. What a window that didn't close
    // normally left behind is offered back when its file is opened again, or on the start screen.

    private void SetDirtyFromPage(bool dirty)
    {
        if (_dirty && !dirty) DropDraft();
        if (!dirty && _diskText != null) _lastText = null; // every change was undone: the file has the current text
        _dirty = dirty;
        UpdateTitle();
    }

    private void SaveDraft(string? text)
    {
        if (!_hasDocument || text == null) return;
        _lastText = text; // in Edit mode nothing else brings the text here
        if (!_dirty || _draftKey == null) return;
        try { Recovery.Default.Save(_draftKey, _path, text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void MoveDraft(string from, string to)
    {
        try { Recovery.Default.Move(from, to); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void DropDraft()
    {
        if (_draftKey != null) Recovery.Default.Delete(_draftKey);
    }

    private void OfferDraft(bool restore)
    {
        if (_draftKey == null || Recovery.Default.Find(_draftKey) is not { } draft) return;
        if (_path != null && Normalize(draft.Text) == _diskText) { DropDraft(); return; }
        Post(new JsonMessage("recovered")
            .Str("key", draft.Key)
            .Str("text", draft.Text)
            .Str("time", DraftTime(draft.Time))
            .Bool("restore", restore));
    }

    private void SendDrafts() =>
        Post(new JsonMessage("drafts").Array("items", Recovery.Default.List().Where(d => d.Key != _draftKey).Take(8), (w, d) =>
        {
            w.WriteStartObject();
            w.WriteString("key", d.Key);
            w.WriteString("name", d.Path == null ? "Untitled" : Path.GetFileName(d.Path));
            if (d.Path != null) w.WriteString("path", d.Path);
            w.WriteString("time", DraftTime(d.Time));
            w.WriteString("preview", DraftPreview(d.Text));
            w.WriteEndObject();
        }));

    private static string DraftTime(DateTime utc)
    {
        var local = utc.ToLocalTime();
        string day = local.Date == DateTime.Today ? "today" : local.Date == DateTime.Today.AddDays(-1) ? "yesterday"
            : local.ToString("MMM d", CultureInfo.InvariantCulture);
        return day + " at " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static string DraftPreview(string text)
    {
        foreach (string line in text.Split('\n'))
        {
            string t = line.Trim().TrimStart('#', '>', '-', '*', ' ');
            if (t.Length > 0) return t.Length > 90 ? t[..90] + "…" : t;
        }
        return "(empty)";
    }

    private void OnDraftAction(string action, string? key)
    {
        if (!Recovery.IsKey(key)) return;
        if (action == "discard")
        {
            Recovery.Default.Delete(key!);
            if (!_hasDocument) SendDrafts();
        }
        else if (action == "restore")
        {
            RestoreDraft(key!);
        }
    }

    private void RestoreDraft(string key)
    {
        if (Recovery.Default.Find(key) is not { } draft) { SendDrafts(); return; }
        RunAfterConfirm(() =>
        {
            if (draft.Path != null && File.Exists(draft.Path)) { LoadFile(draft.Path, restoreDraft: true); return; }
            // An untitled document, or one whose file is gone: it comes back as a new document.
            DiscardChanges();
            _path = null;
            _hasDocument = true;
            _format = TextFormat.Default;
            _diskText = "";
            _lastText = null;
            _draftKey = key;
            Unwatch();
            UpdateTitle();
            SendDocument("", MarkdownRenderer.Render(""), reset: true);
            OfferDraft(restore: true);
        });
    }

    // Saving: the host asks the page for its text ("command" save), the page answers with "save".
    private void RequestSave(bool saveAs)
    {
        if (!_hasDocument) { _afterSave = null; return; }
        if (!_pageReady)
        {
            // The page is gone and may not come back: save the last text it sent.
            var after = _afterSave;
            _afterSave = null;
            if (_lastText == null) return;
            OnSave(_lastText, saveAs, 0);
            if (!_dirty) after?.Invoke();
            return;
        }
        Post(new JsonMessage("command").Str("name", saveAs ? "saveAs" : "save"));
    }

    private void OnSave(string text, bool saveAs, long gen)
    {
        string? target = _path;
        if (saveAs || target == null)
        {
            target = AskSavePath(".md", MarkdownFilter);
            if (target == null) { _afterSave = null; return; }
        }

        try
        {
            _format = DocumentFile.Write(target, text, _format);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _afterSave = null;
            string reason = ex is UnauthorizedAccessException ? "You don't have permission to write to this location." : ex.Message;
            MessageBox.Show(this, $"Could not save {Path.GetFileName(target)}.\n\n{reason}", AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        bool moved = !string.Equals(target, _path, StringComparison.OrdinalIgnoreCase);
        _diskText = Normalize(text);
        _lastText = text;
        _dirty = false;
        DropDraft();
        if (moved)
        {
            _path = target;
            _draftKey = Recovery.KeyFor(target);
            DropDraft();
            Watch(target);
        }
        UpdateTitle();
        AppSettings.AddRecent(target);
        SendRecent();
        Post(new JsonMessage("saved")
            .Num("gen", gen)
            .Str("path", _path)
            .Str("name", Path.GetFileName(_path))
            .Str("dir", Path.GetDirectoryName(_path))
            .Str("encoding", _format.EncodingName)
            .Str("eol", _format.NewLineName)
            .Bool("moved", moved));
    }

    // The page has answered "saved" with whether there are changes made since (typed while the file
    // was being written), so what was waiting for the save can go on without losing them.
    private void OnSaveDone()
    {
        var after = _afterSave;
        _afterSave = null;
        if (after != null) RunAfterConfirm(after);
    }

    private void SetFormat(string? encoding, string? eol)
    {
        var kind = TextFormat.ParseEncoding(encoding) ?? _format.Encoding;
        string newLine = eol == "LF" ? "\n" : eol == "CRLF" ? "\r\n" : _format.NewLine;
        _format = new TextFormat(kind, newLine);
    }

    private string? AskSavePath(string extension, string filter, string? suggestedName = null)
    {
        string baseName = _path == null ? "Untitled" : Path.GetFileNameWithoutExtension(_path);
        using var dlg = new SaveFileDialog
        {
            Title = extension == ".md" ? "Save Markdown" : "Export",
            Filter = filter,
            DefaultExt = extension.TrimStart('.'),
            AddExtension = true,
            OverwritePrompt = true,
            FileName = suggestedName ?? (_path != null && extension == ".md" ? Path.GetFileName(_path) : baseName + extension),
            InitialDirectory = _path != null ? Path.GetDirectoryName(_path) : null,
        };
        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileName : null;
    }

    private void ShowOpenDialog()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Open Markdown",
            Filter = MarkdownFilter,
            InitialDirectory = _path != null ? Path.GetDirectoryName(_path) : null,
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) OpenFile(dlg.FileName);
    }

    private void ShowFolderDialog()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Open folder",
            UseDescriptionForTitle = true,
            InitialDirectory = _path != null ? Path.GetDirectoryName(_path) ?? "" : "",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) Post(new JsonMessage("folder").Str("path", dlg.SelectedPath));
    }

    private static void StartNewWindow(string? path)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (!string.IsNullOrEmpty(path) && File.Exists(path)) psi.ArgumentList.Add(path);
        try { Process.Start(psi); } catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
    }

    private void HandleLink(string href)
    {
        if (Uri.TryCreate(href, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            if (uri.Scheme is "http" or "https" or "mailto") ShellOpen(uri.AbsoluteUri);
            return;
        }

        if (_path == null) return;
        string? target = LocalFiles.Resolve(href, _path);
        if (target != null && LocalFiles.IsMarkdown(target) && File.Exists(target)) OpenFile(target);
    }

    private static void ShellOpen(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
    }

    private static void Reveal(string? path)
    {
        if (string.IsNullOrEmpty(path) || !(File.Exists(path) || Directory.Exists(path))) return;
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
    }

    // ---- Watching the file -------------------------------------------------------------------

    private void Watch(string path)
    {
        Unwatch();
        try
        {
            var w = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                SynchronizingObject = this,
            };
            w.Changed += (_, _) => ScheduleReload();
            w.Created += (_, _) => ScheduleReload();
            w.Renamed += (_, e) => { if (string.Equals(e.FullPath, _path, StringComparison.OrdinalIgnoreCase)) ScheduleReload(); };
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { }
    }

    private void Unwatch()
    {
        _watcher?.Dispose();
        _watcher = null;
        _reloadTimer.Stop();
    }

    private void ScheduleReload()
    {
        _reloadRetries = 0;
        _reloadTimer.Stop();
        _reloadTimer.Start();
    }

    // Another program changed the file. Without local edits the new text simply replaces the old
    // (keeping the scroll position); with local edits the page asks which version to keep.
    private void OnDiskChanged()
    {
        if (_path == null) return;
        LoadedText loaded;
        try
        {
            loaded = DocumentFile.Read(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It may still be being written or replaced: keep what's shown and retry.
            if (++_reloadRetries <= 10) _reloadTimer.Start();
            return;
        }

        string text = Normalize(loaded.Text);
        if (text == _diskText) return; // our own save, or a write that changed nothing
        if (_dirty)
        {
            Post(new JsonMessage("conflict"));
            return;
        }
        var rendered = MarkdownRenderer.Render(loaded.Text);
        _diskText = text;
        _lastText = null;
        _format = loaded.Format;
        SendDocument(loaded.Text, rendered, reset: false);
        OfferDraft(restore: false);
    }

    // ---- Folder tree -------------------------------------------------------------------------

    private void ListFolder(string dir, long req)
    {
        var message = new JsonMessage("list").Str("dir", dir).Num("req", req);
        try
        {
            var entries = FolderListing.List(dir);
            message.Array("entries", entries, (w, entry) =>
            {
                w.WriteStartObject();
                w.WriteString("name", entry.Name);
                w.WriteString("path", entry.Path);
                w.WriteBoolean("dir", entry.IsDirectory);
                w.WriteEndObject();
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            message.Str("error", ex is DirectoryNotFoundException ? "This folder no longer exists." : ex.Message);
        }
        Post(message);
    }

    private void FileOperation(string op, string path, string? name)
    {
        try
        {
            switch (op)
            {
                case "newFile":
                case "newFolder":
                {
                    string clean = ValidName(name);
                    if (op == "newFile" && !LocalFiles.IsMarkdown(clean)) clean += ".md";
                    string target = Path.Combine(path, clean);
                    if (File.Exists(target) || Directory.Exists(target)) { Toast($"\"{clean}\" already exists.", error: true); return; }
                    if (op == "newFolder") Directory.CreateDirectory(target);
                    else File.WriteAllBytes(target, []);
                    Post(new JsonMessage("fsDone").Str("dir", path).Str("path", target));
                    if (op == "newFile") RunAfterConfirm(() => { if (LoadFile(target)) Post(new JsonMessage("command").Str("name", "edit")); });
                    break;
                }
                case "rename":
                {
                    string clean = ValidName(name);
                    string parent = Path.GetDirectoryName(path)!;
                    string target = Path.Combine(parent, clean);
                    if (string.Equals(target, path, StringComparison.Ordinal)) return;
                    bool isDir = Directory.Exists(path);
                    if (!string.Equals(target, path, StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || Directory.Exists(target)))
                    {
                        Toast($"\"{clean}\" already exists.", error: true);
                        return;
                    }
                    if (isDir) Directory.Move(path, target);
                    else
                    {
                        File.Move(path, target);
                        MoveDraft(path, target);
                    }

                    // Follow the open document if it was renamed or is inside a renamed folder.
                    if (_path != null)
                    {
                        string? moved = null;
                        if (string.Equals(_path, path, StringComparison.OrdinalIgnoreCase)) moved = target;
                        else if (isDir && _path.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            moved = target + _path[path.Length..];
                        if (moved != null)
                        {
                            if (isDir) MoveDraft(_path, moved);
                            _path = moved;
                            _draftKey = Recovery.KeyFor(moved);
                            Watch(moved);
                            UpdateTitle();
                            AppSettings.AddRecent(moved);
                            SendRecent();
                            Post(new JsonMessage("moved").Str("path", _path).Str("name", Path.GetFileName(_path)).Str("dir", Path.GetDirectoryName(_path)));
                            if (!_dirty) OfferDraft(restore: false); // the offer on screen is for the old name
                        }
                    }
                    Post(new JsonMessage("fsDone").Str("dir", parent).Str("path", target).Str("from", path));
                    break;
                }
                case "delete":
                {
                    bool isDir = Directory.Exists(path);
                    var delete = new TaskDialogButton("Move to Recycle Bin");
                    var page = new TaskDialogPage
                    {
                        Caption = AppName,
                        Heading = $"Delete \"{Path.GetFileName(path)}\"?",
                        Text = isDir ? "The folder and everything in it will be moved to the Recycle Bin." : "The file will be moved to the Recycle Bin.",
                        Buttons = { delete, TaskDialogButton.Cancel },
                        DefaultButton = TaskDialogButton.Cancel,
                        Icon = TaskDialogIcon.Warning,
                    };
                    if (TaskDialog.ShowDialog(this, page) != delete) return;
                    bool deleted = RecycleBin.Send(Handle, path, out bool cancelled);
                    if (cancelled) { Post(new JsonMessage("fsDone").Str("dir", Path.GetDirectoryName(path))); return; }
                    if (!deleted) { Toast("Could not delete it.", error: true); return; }

                    // The open document stays open, now as unsaved changes, so nothing is lost by accident.
                    if (_path != null && (string.Equals(_path, path, StringComparison.OrdinalIgnoreCase) ||
                        (isDir && _path.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
                    {
                        _lastText ??= _diskText;
                        _diskText = null;
                        Post(new JsonMessage("deleted"));
                    }
                    Post(new JsonMessage("fsDone").Str("dir", Path.GetDirectoryName(path)).Str("from", path));
                    break;
                }
            }
        }
        catch (ArgumentException ex)
        {
            Toast(ex.Message, error: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Toast(ex is UnauthorizedAccessException ? "You don't have permission to do that here." : ex.Message, error: true);
        }
    }

    private static string ValidName(string? name)
    {
        string clean = (name ?? "").Trim().TrimEnd('.');
        if (clean.Length == 0 || clean is "." or ".." || clean.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("That name isn't valid. Names can't contain \\ / : * ? \" < > |");
        return clean;
    }

    // ---- Images and drops --------------------------------------------------------------------

    private void PasteImage(string mime, string base64)
    {
        if (_path == null) { Toast("Save the document first, so pasted images have a folder to go in."); return; }
        if (!Attachments.IsPastableImage(mime) || base64.Length > Attachments.MaxImageBytes * 4 / 3 + 4) return;
        try
        {
            byte[] data = Convert.FromBase64String(base64);
            Post(new JsonMessage("insert").Str("text", Attachments.SavePasted(_path, data, mime, DateTime.Now)));
        }
        catch (FormatException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Toast("Could not save the image: " + ex.Message, error: true);
        }
    }

    private void OnDrop(CoreWebView2WebMessageReceivedEventArgs e, bool intoEditor)
    {
        var files = new List<string>();
        if (e.AdditionalObjects != null)
            foreach (var obj in e.AdditionalObjects)
                if (obj is CoreWebView2File f && !string.IsNullOrEmpty(f.Path)) files.Add(f.Path);
        if (files.Count == 0) return;

        // A Markdown file opens; a folder becomes the sidebar's folder; other files are linked
        // in the document when they're dropped into the editor.
        string? markdown = files.FirstOrDefault(LocalFiles.IsMarkdown);
        if (markdown != null && (!intoEditor || files.Count == 1)) { BeginInvoke(() => OpenFile(markdown)); return; }
        if (files.Count == 1 && Directory.Exists(files[0])) { Post(new JsonMessage("folder").Str("path", files[0])); return; }
        if (!intoEditor) return;
        if (_path == null) { Toast("Save the document first, so dropped files can be linked from it."); return; }

        var sb = new StringBuilder();
        foreach (var file in files)
        {
            if (!File.Exists(file)) continue;
            try
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(Attachments.ForDroppedFile(_path, file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Toast("Could not copy " + Path.GetFileName(file) + ": " + ex.Message, error: true);
            }
        }
        if (sb.Length > 0) Post(new JsonMessage("insert").Str("text", sb.ToString()));
    }

    private void InsertImageFromDialog()
    {
        if (_path == null) { Toast("Save the document first, so images can be linked from it."); return; }
        using var dlg = new OpenFileDialog
        {
            Title = "Insert image",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp;*.svg;*.avif;*.ico|All files (*.*)|*.*",
            Multiselect = true,
            InitialDirectory = Path.GetDirectoryName(_path),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            string text = string.Join("\n", dlg.FileNames.Select(f => Attachments.ForDroppedFile(_path, f)));
            Post(new JsonMessage("insert").Str("text", text));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Toast("Could not insert the image: " + ex.Message, error: true);
        }
    }

    private void FormatTable(JsonElement m)
    {
        var lines = m.GetProperty("lines").EnumerateArray().Select(l => l.GetString() ?? "").ToList();
        string? formatted = TableFormatter.Format(lines);
        if (formatted == null) { Toast("Put the cursor in a table to format it."); return; }
        Post(new JsonMessage("replaceLines")
            .Num("doc", _docId)
            .Num("from", m.GetProperty("from").GetInt64())
            .Num("to", m.GetProperty("to").GetInt64())
            .Str("text", formatted));
    }

    // ---- Export ------------------------------------------------------------------------------

    private async Task ExportPdfAsync()
    {
        if (_web == null || !_hasDocument) return;
        string? target = AskSavePath(".pdf", "PDF (*.pdf)|*.pdf");
        if (target == null) return;

        var settings = _web.Environment.CreatePrintSettings();
        settings.ShouldPrintBackgrounds = true;
        settings.ShouldPrintHeaderAndFooter = false;
        settings.MarginTop = settings.MarginBottom = 0.6;
        settings.MarginLeft = settings.MarginRight = 0.6;
        bool ok;
        try { ok = await _web.PrintToPdfAsync(target, settings); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException) { ok = false; }
        ExportDone(target, ok);
    }

    private void ExportHtml(string body, string title)
    {
        string? target = AskSavePath(".html", "Web page (*.html)|*.html");
        if (target == null) return;
        bool ok = true;
        var leftOut = new List<string>();
        try { File.WriteAllText(target, HtmlExport.Build(title, body, _path, leftOut), new UTF8Encoding(false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException) { ok = false; }
        ExportDone(target, ok, leftOut);
    }

    private void ExportDone(string target, bool ok, List<string>? leftOut = null)
    {
        if (!ok) { Toast("Could not export to " + Path.GetFileName(target) + ".", error: true); return; }
        _lastExport = target;
        string? note = leftOut is { Count: > 0 }
            ? $"without {string.Join(", ", leftOut)} (over {HtmlExport.MaxEmbeddedImage / (1024 * 1024)} MB)" : null;
        Post(new JsonMessage("exported").Str("path", target).Str("name", Path.GetFileName(target)).Str("note", note));
    }
}

internal static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    // Windows still asks when the item can't go to the Recycle Bin (network drives, items too big for
    // it) and would be deleted for good; answering No there sets cancelled.
    public static bool Send(IntPtr owner, string path, out bool cancelled)
    {
        const uint FO_DELETE = 3;
        const int ERROR_CANCELLED = 1223;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_WANTNUKEWARNING = 0x4000;
        var op = new SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_WANTNUKEWARNING,
        };
        int result = SHFileOperation(ref op);
        cancelled = op.fAnyOperationsAborted != 0 || result == ERROR_CANCELLED;
        return result == 0 && !cancelled;
    }
}
