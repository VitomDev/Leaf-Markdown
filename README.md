<p align="center"><img src="assets/logo.png" width="96" alt="Leaf Markdown"></p>

# 🍃 Leaf Markdown — Markdown Reader and Editor
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

A fast Markdown reader and editor for Windows 10/11, built with C# and WebView2.  
It opens `.md` files beautifully rendered, like a PDF reader for Markdown, and lets you write them with a live preview side by side. Everything you need to work on Markdown, without installing a code editor.

<p align="center"><img src="assets/screenshots/screenshot-1.png" width="640" alt="Leaf Markdown in reading mode"></p>

---

## 🚀 Features

**Reading**
- GitHub-style rendering: tables, task lists, footnotes, alerts (`> [!NOTE]`), emoji (`:rocket:` → 🚀), images and syntax-highlighted code
- Opens almost instantly; the editor is only loaded the first time you edit
- Follows the Windows light or dark theme and accent color, title bar included
- Live reload: when another program saves the file, the view updates and keeps your reading position
- Zoom with `Ctrl` + mouse wheel and find in the document with `Ctrl+F`
- Links to other `.md` files open in the same window; external links open in your browser

**Editing**
- Three modes: **Read**, **Split** (editor and live preview side by side, with synced scrolling) and **Edit**
- A real code editor ([CodeMirror 6](https://codemirror.net)): Markdown syntax colors, undo history, multiple cursors, find and replace with regular expressions, go to line
- Toolbar and shortcuts for bold, italic, links, headings, lists, task lists, quotes, code and tables
- Spell check with Windows' own spell checker, in your Windows display language (the menu shows which one; code, URLs and links are skipped); right-click a word for suggestions
- Paste a URL over selected text to turn it into a link
- Lists continue on `Enter` and indent with `Tab`; `Tab` also moves between table cells, and `Alt+Shift+F` lines a table up
- Paste or drop images: they are saved in an `assets` folder next to the document and linked for you
- Tick task boxes straight from the preview
- Keeps each file's encoding (UTF-8, UTF-8 with BOM, UTF-16, Windows-1252) and line endings, and changes them from the status bar
- Safe saving: the file is written to a temporary copy first, so a crash never leaves it half-written
- Warns you before closing with unsaved changes, and when the file changed on disk while you were editing it
- Never lose your work: while there are unsaved changes, Leaf keeps a copy of them. If Leaf or Windows closes unexpectedly, they're offered back the next time you open the file, or on the start screen for untitled documents

**Organizing**
- **Outline** of the headings: click one to jump to it
- **Files** sidebar with the document's folder (or any folder you open): create, rename and delete files and folders (deleted items go to the Recycle Bin)
- Recent files on the start screen and in the taskbar jump list
- **Export** to PDF or to a standalone HTML file with the images embedded, or print

**Safe with untrusted files**: embedded HTML is sanitized and scripts never run. For the same reason MathML (`<math>`) is not shown and image maps are not clickable. Images on your PC are shown from disk, and images a document links from the web are loaded from there.

<p align="center"><img src="assets/screenshots/screenshot-2.png" width="640" alt="Leaf Markdown in split mode with the outline"></p>

---

## 📦 Install

Download `LeafSetup.exe` from [Releases](https://github.com/VitomDev/Leaf-Markdown/releases/latest) and run it.

> 🧰 **Recommended:** install it with [Vitool Box](https://github.com/VitomDev/Vitool-Box), which keeps all VitomDev apps in one place and installs or removes them with a switch.

- Per-user install, no admin rights needed
- Adds Leaf Markdown to the Start menu and opens `.md` files with it
- Needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64); the installer warns you if it's missing

Prefer a portable version? Download `LeafMarkdown.exe` and, to associate it with `.md` files, run `LeafMarkdown.exe --register` once (`--unregister` undoes it).

---

## 🖱️ Usage

Open a file by double-clicking it, dropping it on the window, with `Ctrl+O` or from the command line (`LeafMarkdown.exe "file.md"`). Switch modes with the **Read / Split / Edit** buttons or `Ctrl+E`. Leaf remembers the last mode, the sidebar and the window size. `F1` shows every shortcut.

| Action | Shortcut |
| --- | --- |
| New document / new window | `Ctrl + N` / `Ctrl + Shift + N` |
| Open / save / save as | `Ctrl + O` / `Ctrl + S` / `Ctrl + Shift + S` |
| Print / reload from disk / close | `Ctrl + P` / `F5` / `Ctrl + W` |
| Switch between reading and editing | `Ctrl + E` |
| Files sidebar / outline | `Ctrl + Shift + E` / `Ctrl + Shift + O` |
| Find (find and replace while editing) | `Ctrl + F` |
| Zoom | `Ctrl` + mouse wheel (`Ctrl + 0` resets) |
| Bold / italic / strikethrough | `Ctrl + B` / `Ctrl + I` / `Ctrl + Shift + X` |
| Link | `Ctrl + K` |
| Inline code / code block | ``Ctrl + ` `` / ``Ctrl + Shift + ` `` |
| Heading level | `Ctrl + 1` … `Ctrl + 6` |
| Numbered / bulleted / task list | `Ctrl + Shift + 7` / `8` / `9` |
| Quote | `Ctrl + Shift + .` |
| Indent a list item, or next table cell | `Tab` (`Shift + Tab` goes back) |
| Format the table | `Alt + Shift + F` |
| Select next occurrence / add a cursor | `Ctrl + D` / `Ctrl` + click |
| Select a column | `Alt` + drag |
| Go to line / word wrap | `Ctrl + G` / `Alt + Z` |

The **⋯** menu has the rest: open a folder, open recent, export to PDF or HTML, word wrap, line numbers, spell check, synced scrolling and show in Explorer.

---

## ⚡ Performance

Measured on the development PC (Windows 11):

| | |
| --- | --- |
| Launch to a rendered document | ~0.4 s (first paint at ~0.35 s) |
| Idle CPU (30 s, reading) | 0 ms |
| Memory, reading | 15 MB private for `LeafMarkdown.exe`, ~125 MB with WebView2's processes |
| Memory, split mode | ~140 MB with WebView2's processes |
| Live preview | Re-renders only the blocks that changed, with a short delay that grows with the document |
| `LeafMarkdown.exe` / installer | 4.0 MB / 3.2 MB |

---

## 🔧 Build

Requirements: .NET 10 SDK and Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

```powershell
.\build.ps1
```

It runs the tests, publishes the app to `build/app/` and writes the installer to `dist/LeafSetup.exe`. Add `-SkipTests` to skip the tests or `-SkipInstaller` to build the app only.

The editor's CodeMirror bundle (`src/LeafMarkdown/Web/codemirror.min.js`) is committed, so Node.js isn't needed to build. To rebuild it from the pinned packages in `scripts/codemirror/`, run `.\scripts\build-codemirror.ps1`.

---

## 📚 Dependencies

- [Markdig](https://github.com/xoofx/markdig) — Markdown parsing
- [Microsoft WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2) — rendering, through the WebView2 Runtime built into Windows
- [CodeMirror 6](https://codemirror.net) and [Lezer](https://lezer.codemirror.net) — the text editor, bundled into the app
- [highlight.js](https://github.com/highlightjs/highlight.js) — code syntax highlighting
- [github-markdown-css](https://github.com/sindresorhus/github-markdown-css) — GitHub-style look

Everything is embedded in `LeafMarkdown.exe`: nothing else is downloaded or installed. See [third-party notices](THIRD-PARTY-NOTICES.md) for licenses.

---

## 🪟 Compatibility

Windows 10 and Windows 11, 64-bit.

---

## 🧪 Project Status

✅ Stable.  
This project is fully functional as-is and ready to use.
Future updates to improve features or the interface are not ruled out.

---

## 📄 License

[MIT](LICENSE) © VitomDev

The names and logos are not covered by the license: see [TRADEMARKS.md](TRADEMARKS.md). 💸 Leaf is free: if you paid for it, you were scammed. Get it only from GitHub or Vitool Box.

---

## 📲 Contact

Feel free to reach out or follow me:

- 🐙 GitHub: [@VitomDev](https://github.com/VitomDev)
- 🐦 Twitter/X: [@VitomDev](https://twitter.com/VitomDev)
- 🎮 Twitch: [@VitomDev](https://www.twitch.tv/VitomDev)
- 💼 LinkedIn: [VitomDev](https://www.linkedin.com/in/víctor-escós-batalla/)
