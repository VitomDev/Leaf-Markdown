// Leaf's UI. The host (MainForm.cs) owns files and renders Markdown; this page shows everything.
// Document HTML is untrusted: it's sanitized here, and the page's CSP blocks any script anyway.
(() => {
  'use strict';
  const host = window.chrome.webview;
  // Every message says which document it's about, so the host can ignore those about a previous one.
  // Half an emoji (a lone surrogate, e.g. from a paste) can't be read by the host nor saved in any
  // encoding: it goes as U+FFFD, or the whole message would be lost.
  const wellFormed = v => typeof v === 'string' ? v.toWellFormed() : Array.isArray(v) ? v.map(wellFormed) : v;
  const post = msg => {
    const out = { doc: state.docId };
    for (const [key, value] of Object.entries(msg)) out[key] = wellFormed(value);
    host.postMessage(out);
  };

  // UI elements are looked up once, before any document is shown: a heading in the document
  // could otherwise get the same id.
  const $ = id => document.getElementById(id);
  const ui = {
    app: $('lf-app'), bar: $('lf-bar'), btnSide: $('lf-btn-side'), name: $('lf-name'), dirty: $('lf-dirty'),
    tools: $('lf-tools'), modes: $('lf-modes'), btnMore: $('lf-btn-more'), banner: $('lf-banner'),
    side: $('lf-side'), sideTabs: $('lf-side-tabs'), files: $('lf-files'), rootName: $('lf-root-name'),
    btnNewFile: $('lf-btn-newfile'), btnNewFolder: $('lf-btn-newfolder'), btnOpenFolder: $('lf-btn-openfolder'),
    tree: $('lf-tree'), outline: $('lf-outline'), sideResizer: $('lf-side-resizer'), editor: $('lf-editor'),
    splitResizer: $('lf-split-resizer'), preview: $('lf-preview'), start: $('lf-start'), content: $('lf-content'),
    status: $('lf-status'), words: $('lf-words'), pos: $('lf-pos'), encoding: $('lf-encoding'), eol: $('lf-eol'),
    toast: $('lf-toast'), dialogLayer: $('lf-dialog-layer'), dialog: $('lf-dialog'),
  };

  const DEFAULTS = {
    mode: 'read', lastEdit: 'split', side: false, sideTab: 'files', sideW: 248, split: 0.5,
    wrap: true, lineNumbers: false, spell: true, sync: true, root: null,
  };
  const settings = { ...DEFAULTS };

  const state = {
    version: '',
    hasDoc: false,
    doc: null,              // { path, name, dir, encoding, eol }
    docId: 0,               // the host's number for it
    text: '',               // the document's text while the editor isn't loaded
    editor: null,
    editorLoading: null,
    mode: 'read',
    savedDoc: null,         // editor document at the last load/save (CodeMirror Text)
    forcedDirty: false,     // dirty without an edit: encoding/line ending change, file deleted
    dirty: false,
    saveGen: 0,
    pendingSaves: new Map(),
    renderSeq: 0,
    shownSeq: 0,
    renderTimer: 0,
    renderPending: false,
    renderWaiters: [],
    previewStale: false,
    tooLarge: false,        // the preview is only a note: too big to render
    plain: false,           // the preview shows the source: the document couldn't be rendered
    scrollLeader: 'editor',
    anchors: null,
    recent: [],
    drafts: [],             // unsaved changes left by windows that didn't close normally
    tree: { root: null, forced: null, expanded: new Set(), lists: new Map(), req: 0, pending: new Map() },
    lastFocus: null,
  };

  // ---- Icons -------------------------------------------------------------------------------

  const glyph = (code, cls = 'lf-glyph') => {
    const i = document.createElement('i');
    i.className = cls;
    i.textContent = String.fromCodePoint(code);
    i.setAttribute('aria-hidden', 'true');
    return i;
  };
  const G = {
    nav: 0xE700, more: 0xE712, add: 0xE710, newFolder: 0xE8F4, openFolder: 0xE838, folder: 0xE8B7,
    doc: 0xE8A5, right: 0xE76C, down: 0xE70D, link: 0xE71B, picture: 0xE8B9, bullets: 0xE8FD,
    code: 0xE943, search: 0xE721, check: 0xE73E, save: 0xE74E, open: 0xE8E5, print: 0xE749,
    share: 0xE72D, newWindow: 0xE78B, info: 0xE946, keyboard: 0xE92E, rename: 0xE8AC, del: 0xE74D,
    copy: 0xE8C8, recent: 0xE81C, pdf: 0xEA90, globe: 0xE774, edit: 0xE70F, close: 0xE711,
  };
  ui.btnSide.append(glyph(G.nav));
  ui.btnMore.append(glyph(G.more));
  ui.btnNewFile.append(glyph(G.add));
  ui.btnNewFolder.append(glyph(G.newFolder));
  ui.btnOpenFolder.append(glyph(G.openFolder));

  const svg = path => {
    const ns = 'http://www.w3.org/2000/svg';
    const s = document.createElementNS(ns, 'svg');
    s.setAttribute('viewBox', '0 0 16 16');
    s.setAttribute('aria-hidden', 'true');
    const p = document.createElementNS(ns, 'path');
    p.setAttribute('d', path);
    s.append(p);
    return s;
  };
  const SVG = {
    ol: 'M6 4h8M6 8h8M6 12h8M2 2.5h1v3M2 5.5h1.4M1.8 9.6q.4-.6 1-.6t.8.6q0 .5-1.8 2h1.9',
    quote: 'M3 4.5v7M6 5h7M6 8h7M6 11h5',
    table: 'M2 3h12v10H2zM2 6.5h12M2 9.75h12M6 3v10M10 3v10',
    codeBlock: 'M2.5 2.5h11v11h-11zM6 6 4.5 8 6 10M10 6l1.5 2L10 10',
    task: 'M2.5 3.5h4v4h-4zM3.5 5.5l1 1 1.5-2M2.5 10h4v4h-4zM9 5.5h5M9 12h5',
    strike: 'M3 8h10M10.8 5.2C10.5 3.9 9.4 3 8 3 6.3 3 5 4 5 5.3c0 .9.5 1.6 1.4 2M5.2 10.8C5.5 12.1 6.6 13 8 13c1.7 0 3-1 3-2.3 0-.5-.1-.9-.4-1.2',
  };

  // ---- Settings ----------------------------------------------------------------------------

  let settingsTimer = 0;
  function saveSettings() {
    clearTimeout(settingsTimer);
    settingsTimer = setTimeout(() => post({ type: 'settings', value: settings }), 300);
  }

  function applyLayoutSettings() {
    document.documentElement.style.setProperty('--side-w', settings.sideW + 'px');
    document.documentElement.style.setProperty('--split-a', settings.split.toFixed(4));
    document.documentElement.style.setProperty('--split-b', (1 - settings.split).toFixed(4));
  }

  // ---- Sanitizing and rendering ------------------------------------------------------------

  const BLOCKED = new Set(['SCRIPT', 'STYLE', 'IFRAME', 'FRAME', 'FRAMESET', 'OBJECT', 'EMBED', 'APPLET',
    'META', 'BASE', 'LINK', 'FORM', 'NOSCRIPT', 'PORTAL', 'AUDIO', 'VIDEO', 'SOURCE', 'TRACK', 'DIALOG', 'TEMPLATE', 'SLOT',
    // Parsed differently the second time (when the page is exported), which could turn text into elements.
    'XMP', 'NOEMBED', 'NOFRAMES', 'PLAINTEXT', 'MATH']);
  const URL_ATTRS = new Set(['href', 'src', 'xlink:href', 'action', 'formaction', 'poster', 'background', 'data', 'srcset']);
  const SAFE_URL = /^(https?:|mailto:|data:image\/(png|jpe?g|gif|webp|bmp)[;,]|#|[^:]*$)/i;

  // An element's id is also a property of window, below the page's own variables but above what
  // window inherits from EventTarget and Object: id="addEventListener" would break the editor.
  // These ids, and the ones Leaf's own UI uses, are renamed; data-lf-id keeps the original, so
  // links to them still work.
  const RESERVED_IDS = new Set([...Object.getOwnPropertyNames(EventTarget.prototype), ...Object.getOwnPropertyNames(Object.prototype), 'CM', 'LeafEditor']);
  const isReservedId = id => id.startsWith('lf-') || RESERVED_IDS.has(id);

  function sanitize(fragment) {
    const walker = document.createTreeWalker(fragment, NodeFilter.SHOW_ELEMENT);
    const remove = [];
    for (let el = walker.nextNode(); el; el = walker.nextNode()) {
      if (BLOCKED.has(el.tagName.toUpperCase())) { remove.push(el); continue; }
      // An SVG animation can give a link or an image an address nobody has checked.
      if (/href$/i.test((el.getAttribute('attributeName') || '').trim())) { remove.push(el); continue; }
      for (const attr of [...el.attributes]) {
        const name = attr.name.toLowerCase();
        if (name.startsWith('on') || name === 'srcset' || name === 'srcdoc' || name === 'formaction' ||
            name === 'autofocus' || name === 'contenteditable' || name === 'popover' || name.startsWith('data-lf')) {
          el.removeAttribute(attr.name);
        } else if (name === 'name' && el.tagName !== 'A') {
          // <img name="createElement"> would replace document.createElement.
          el.removeAttribute(attr.name);
        } else if (name === 'id' && isReservedId(attr.value)) {
          el.setAttribute('data-lf-id', attr.value);
          el.setAttribute('id', 'doc-' + attr.value);
        } else if (URL_ATTRS.has(name) && !SAFE_URL.test(attr.value.trim())) {
          // Paths on this PC, which the host checks: only where it gets to see them.
          if (/^([a-z]:[\\/]|file:)/i.test(attr.value.trim()) &&
              (el.tagName === 'IMG' && name === 'src' || el.tagName === 'A' && name === 'href')) continue;
          el.removeAttribute(attr.name);
        }
      }
      if (el.tagName === 'INPUT') el.setAttribute('disabled', '');
      if (el.tagName === 'IMG') fixImage(el);
    }
    remove.forEach(el => el.remove());
  }

  // The browser can't resolve paths like ../img.png or C:\x.png against the document's folder,
  // so the raw path is handed to the host, which resolves it and serves image files only.
  function fixImage(img) {
    const src = (img.getAttribute('src') || '').trim();
    if (!src || /^(https?:|data:)/i.test(src)) return;
    img.setAttribute('data-lf-src', src);
    img.setAttribute('src', '/local?p=' + encodeURIComponent(src));
  }

  const signatures = new WeakMap();
  const LINE_ATTR = / data-line="\d+"/g;
  const signature = node => node.nodeType === 1 ? node.outerHTML.replace(LINE_ATTR, '')
    : node.nodeType === 3 ? '#' + node.data : '';

  // Only the blocks that changed are replaced, so typing doesn't reload images or redo highlighting.
  function renderPreview(html, reset) {
    const tpl = document.createElement('template');
    tpl.innerHTML = html;
    sanitize(tpl.content);
    const fresh = [...tpl.content.childNodes];
    const freshSigs = fresh.map(signature);
    const old = reset ? [] : [...ui.content.childNodes];
    if (reset) ui.content.replaceChildren();
    const oldSigs = old.map(n => signatures.get(n) ?? signature(n));

    let head = 0;
    while (head < old.length && head < fresh.length && oldSigs[head] === freshSigs[head]) head++;
    let tail = 0;
    while (tail < old.length - head && tail < fresh.length - head &&
           oldSigs[old.length - 1 - tail] === freshSigs[fresh.length - 1 - tail]) tail++;

    // Kept blocks may have moved to other source lines.
    for (let i = 0; i < head; i++) copyLines(old[i], fresh[i]);
    for (let i = 1; i <= tail; i++) copyLines(old[old.length - i], fresh[fresh.length - i]);

    const anchor = tail ? old[old.length - tail] : null;
    for (let i = head; i < old.length - tail; i++) old[i].remove();
    const added = fresh.slice(head, fresh.length - tail);
    added.forEach((n, i) => signatures.set(n, freshSigs[head + i]));
    const frag = document.createDocumentFragment();
    for (const n of added) frag.append(n); // not append(...added): too many arguments overflow the stack
    // One search for all of them: one per block takes minutes in a document with many.
    frag.querySelectorAll('pre code[class*="language-"]').forEach(el => { try { hljs.highlightElement(el); } catch { } });
    ui.content.insertBefore(frag, anchor);
    setTaskBoxes();
    state.anchors = null;
    if (reset) ui.preview.scrollTop = 0;
    scheduleOutline();
  }

  function notePlain(plain) {
    if (plain && !state.plain) toast("This document is nested too deeply to be shown formatted, so you're seeing its source.", { error: true });
    state.plain = plain;
  }

  function copyLines(target, source) {
    if (target.nodeType !== 1) return;
    if (source.hasAttribute('data-line')) target.setAttribute('data-line', source.getAttribute('data-line'));
    const a = target.querySelectorAll('[data-line]');
    const b = source.querySelectorAll('[data-line]');
    if (a.length !== b.length) return;
    for (let i = 0; i < a.length; i++) a[i].setAttribute('data-line', b[i].getAttribute('data-line'));
  }

  // Task boxes are clickable while editing, and flip [ ] / [x] in the source.
  function setTaskBoxes() {
    const editing = state.mode !== 'read' && state.editor;
    ui.content.querySelectorAll('li.task-list-item > input[type=checkbox]').forEach(box => {
      if (editing) box.removeAttribute('disabled'); else box.setAttribute('disabled', '');
    });
  }

  // ---- Document state ----------------------------------------------------------------------

  function currentText() { return state.editor ? state.editor.getText() : state.text; }

  // always: tell the host even if nothing changed here, because it may think otherwise.
  function updateDirty(always = false) {
    const dirty = state.forcedDirty || (state.editor && state.savedDoc !== null && !state.editor.doc.eq(state.savedDoc)) || false;
    if (dirty === state.dirty && !always) return;
    state.dirty = dirty;
    ui.dirty.hidden = !dirty;
    post({ type: 'dirty', value: dirty });
  }

  function setDocInfo(info) {
    state.doc = { path: info.path, name: info.name, dir: info.dir, encoding: info.encoding ?? state.doc?.encoding, eol: info.eol ?? state.doc?.eol };
    ui.name.textContent = info.name;
    ui.name.title = info.path || 'Not saved yet';
    updateStatusFormat();
  }

  // The host moves on to the new document only when it's told that the page has: with changes it
  // didn't know about, typed while it was reading the file, the page keeps the current one.
  function onDoc(msg) {
    if (state.hasDoc && (msg.over !== state.docId || (state.dirty && !msg.discard))) {
      post({ type: 'refused', id: msg.id });
      return;
    }
    if (state.editor) {
      const { savedDoc } = state;
      state.savedDoc = null; // or the new text would count as a change
      try { state.editor.setText(msg.text, !msg.reset); }
      catch (e) {
        console.error(e);
        state.savedDoc = savedDoc;
        post({ type: 'refused', id: msg.id, failed: true });
        return;
      }
      state.savedDoc = state.editor.doc;
    }
    state.hasDoc = true;
    state.docId = msg.id;
    post({ type: 'shown', id: msg.id });
    ui.start.hidden = true;
    ui.content.hidden = false;
    setDocInfo(msg);
    state.text = msg.text;
    state.tooLarge = msg.tooLarge;
    state.forcedDirty = msg.dirty; // unsaved changes put back after the page restarted
    clearTimeout(backupTimer);
    backupTimer = 0;
    hideBanner();
    updateDirty(true);
    // Whatever happens to the preview, the rest of the page must move on to this document.
    try { renderPreview(msg.html, msg.reset); }
    catch (e) {
      console.error(e);
      ui.content.replaceChildren();
      state.tooLarge = true;
      toast('The preview could not be shown.', { error: true });
    }
    if (msg.reset) state.plain = false;
    notePlain(msg.plain);
    state.shownSeq = state.renderSeq;
    state.previewStale = false;
    state.renderPending = false;
    clearTimeout(state.renderTimer);
    // A render of the previous text may never be answered: don't leave a print or an export waiting.
    state.renderWaiters.splice(0).forEach(w => w.resolve());
    updateWords();

    if (msg.reset) {
      const forced = state.tree.forced;
      if (forced && !(msg.path && inside(msg.path, forced))) state.tree.forced = null;
      setupTree();
      // New documents start in the editor; files open in the last mode used.
      const mode = !msg.path || (msg.text === '' && settings.mode === 'read') ? settings.lastEdit : settings.mode;
      setMode(mode, { keepSetting: true });
    } else {
      markTreeCurrent();
    }
    setModesEnabled(true);
  }

  function showStart() {
    state.hasDoc = false;
    state.doc = null;
    ui.name.textContent = '';
    ui.dirty.hidden = true;
    ui.content.hidden = true;
    ui.content.replaceChildren();
    setMode('read', { keepSetting: true });
    setModesEnabled(false);
    renderStart();
    ui.start.hidden = false;
    setupTree();
  }

  function renderStart() {
    const h1 = document.createElement('h1');
    h1.textContent = 'Leaf Markdown';
    const actions = document.createElement('div');
    actions.className = 'lf-actions';
    const action = (label, code, fn) => {
      const b = document.createElement('button');
      b.className = 'lf-btn';
      b.append(glyph(code), document.createTextNode(label));
      b.addEventListener('click', fn);
      return b;
    };
    actions.append(
      action('New file', G.add, () => post({ type: 'cmd', name: 'new' })),
      action('Open file…', G.open, () => post({ type: 'cmd', name: 'open' })),
      action('Open folder…', G.openFolder, () => post({ type: 'cmd', name: 'openFolder' })),
    );
    const parts = [h1, actions];
    if (state.drafts.length) {
      const box = document.createElement('div');
      box.className = 'lf-recent lf-drafts';
      const h2 = document.createElement('h2');
      h2.textContent = 'Unsaved changes';
      box.append(h2);
      for (const item of state.drafts) {
        const row = document.createElement('div');
        row.className = 'lf-recent-item lf-draft';
        row.tabIndex = 0;
        row.title = (item.path || 'Untitled document') + ': changes from ' + item.time + ' that were never saved. Click to restore them.';
        const text = document.createElement('div');
        text.className = 'lf-draft-text';
        const b = document.createElement('b');
        b.textContent = item.name;
        const s = document.createElement('span');
        s.textContent = item.time + ' · ' + item.preview;
        text.append(b, s);
        const discard = document.createElement('button');
        discard.className = 'lf-icon-btn';
        discard.title = 'Discard these changes';
        discard.append(glyph(G.close));
        discard.addEventListener('click', e => { e.stopPropagation(); post({ type: 'draft', action: 'discard', key: item.key }); });
        row.append(text, discard);
        const restore = () => post({ type: 'draft', action: 'restore', key: item.key });
        row.addEventListener('click', restore);
        row.addEventListener('keydown', e => { if (e.key === 'Enter') restore(); if (e.key === 'Delete') discard.click(); });
        box.append(row);
      }
      parts.push(box);
    }
    if (state.recent.length) {
      const box = document.createElement('div');
      box.className = 'lf-recent';
      const h2 = document.createElement('h2');
      h2.textContent = 'Recent';
      box.append(h2);
      for (const item of state.recent.slice(0, 8)) {
        const row = document.createElement('div');
        row.className = 'lf-recent-item';
        row.tabIndex = 0;
        const b = document.createElement('b');
        b.textContent = item.name;
        const s = document.createElement('span');
        s.textContent = item.dir;
        row.append(b, s);
        row.title = item.path;
        const open = () => post({ type: 'open', path: item.path });
        row.addEventListener('click', open);
        row.addEventListener('keydown', e => { if (e.key === 'Enter') open(); });
        box.append(row);
      }
      parts.push(box);
    }
    const hint = document.createElement('div');
    hint.className = 'lf-hint';
    hint.append('Or drop a Markdown file here. ');
    const k = document.createElement('kbd');
    k.textContent = 'F1';
    hint.append(k, ' shows the keyboard shortcuts.');
    parts.push(hint);
    ui.start.replaceChildren(...parts);
  }

  // ---- Modes -------------------------------------------------------------------------------

  function setModesEnabled(on) {
    ui.modes.querySelectorAll('button').forEach(b => { b.disabled = !on; });
  }

  let modeTurn = 0;
  async function setMode(mode, { keepSetting = false } = {}) {
    if (!state.hasDoc && mode !== 'read') return;
    const turn = ++modeTurn;
    const wasEditing = state.mode !== 'read';
    if (mode !== 'read') {
      try { await ensureEditor(); }
      catch { toast('The editor could not be loaded.', { error: true }); return; }
      if (turn !== modeTurn) return; // another mode was set while the editor loaded
    }
    const leaving = state.mode;
    state.mode = mode;
    if (!keepSetting) {
      settings.mode = mode;
      if (mode !== 'read') settings.lastEdit = mode;
      saveSettings();
    }
    ui.app.classList.remove('mode-read', 'mode-split', 'mode-edit');
    ui.app.classList.add('mode-' + mode);
    ui.app.classList.toggle('editing', mode !== 'read');
    ui.modes.querySelectorAll('button').forEach(b => b.setAttribute('aria-checked', String(b.dataset.mode === mode)));
    ui.editor.hidden = mode === 'read';
    ui.splitResizer.hidden = mode !== 'split';
    ui.tools.hidden = mode === 'read';
    ui.status.hidden = mode === 'read' || !state.hasDoc;
    post({ type: 'mode', editing: mode !== 'read' });
    setTaskBoxes();

    if (mode !== 'read' && state.editor) {
      if (state.previewStale && mode === 'split') scheduleRender(0);
      updateCursor();
      if (leaving === 'read' || !wasEditing) {
        // Open the editor where the reader was.
        const line = previewTopLine();
        requestAnimationFrame(() => {
          if (line != null) state.editor.scrollToLine(line);
          state.editor.focus();
        });
      }
    } else if (mode === 'read') {
      if (state.previewStale) scheduleRender(0);
      if (leaving !== 'read' && state.editor) {
        const line = state.editor.topLine();
        requestAnimationFrame(() => syncPreviewTo(line));
      }
      ui.preview.focus({ preventScroll: true });
    }
    if (mode === 'split' && state.editor) requestAnimationFrame(() => syncPreviewTo(state.editor.topLine()));
  }

  function toggleEdit() {
    if (!state.hasDoc) return;
    setMode(state.mode === 'read' ? (settings.lastEdit || 'split') : 'read');
  }

  function loadScript(src) {
    return new Promise((resolve, reject) => {
      const s = document.createElement('script');
      s.src = src;
      s.onload = resolve;
      s.onerror = reject;
      document.head.append(s);
    });
  }

  function ensureEditor() {
    if (state.editor) return Promise.resolve(state.editor);
    if (!state.editorLoading) {
      state.editorLoading = loadScript('/codemirror.min.js')
        .then(() => loadScript('/editor.js'))
        .then(() => {
          state.editor = window.LeafEditor.create(ui.editor, {
            doc: state.text,
            wrap: settings.wrap,
            lineNumbers: settings.lineNumbers,
            spellcheck: settings.spell,
            post,
            docId: () => state.docId,
            onChange: onEditorChange,
            onCursor: () => { if (!cursorQueued) { cursorQueued = true; requestAnimationFrame(updateCursor); } },
            onFormatTable: formatTable,
            onToggleWrap: () => toggleSetting('wrap'),
          });
          state.savedDoc = state.editor.doc;
          buildTools();
          const scroller = ui.editor.querySelector('.cm-scroller');
          scroller.addEventListener('scroll', onEditorScroll, { passive: true });
          for (const ev of ['wheel', 'pointerdown', 'keydown']) ui.editor.addEventListener(ev, () => { state.scrollLeader = 'editor'; }, { passive: true, capture: true });
          return state.editor;
        });
      state.editorLoading.catch(() => { state.editorLoading = null; });
    }
    return state.editorLoading;
  }

  function onEditorChange(external) {
    if (external) return; // onDoc does the rest
    updateDirty();
    scheduleRender();
    scheduleWords();
    scheduleBackup();
  }

  // ---- Unsaved changes recovery ------------------------------------------------------------

  // While there are unsaved changes the host keeps a copy of them on disk (Recovery.cs), so a
  // crash or a power cut doesn't lose them: 1.5 s after typing stops, and every 10 s while it goes on.
  let backupTimer = 0, backupSince = 0;
  function scheduleBackup() {
    const now = Date.now();
    if (!backupTimer) backupSince = now;
    clearTimeout(backupTimer);
    backupTimer = setTimeout(() => {
      backupTimer = 0;
      if (state.dirty && state.editor) post({ type: 'backup', text: state.editor.getText() });
    }, Math.max(0, Math.min(1500, backupSince + 10000 - now)));
  }

  // The host deletes the draft only when it's told that its text is in the editor.
  async function restoreDraft(msg) {
    const docId = state.docId;
    if (state.mode === 'read') await setMode(settings.lastEdit || 'split', { keepSetting: true });
    await ensureEditor().catch(() => null);
    if (state.docId !== docId) return; // another document is open now: the draft stays for the next time
    if (state.editor) state.editor.replaceAll(msg.text);
    if (!state.editor || state.editor.getText() !== msg.text.replace(/\r\n?/g, '\n')) {
      offerDraft(msg);
      return;
    }
    state.editor.focus();
    post({ type: 'draft', action: 'restored', key: msg.key });
    toast('Your unsaved changes are back. Save them to keep them.');
  }

  // Changes a window that didn't close normally left for this document.
  function onRecovered(msg) {
    if (msg.restore) restoreDraft(msg);
    else offerDraft(msg);
  }

  function offerDraft(msg) {
    const more = msg.more ? ` There ${msg.more === 1 ? 'is 1 older copy' : `are ${msg.more} older copies`} too.` : '';
    showBanner(`This file has changes from ${msg.time} that were never saved.` + more, [
      { label: 'Discard', run: () => post({ type: 'draft', action: 'discard', key: msg.key }) },
      { label: 'Restore', primary: true, run: () => restoreDraft(msg) },
    ]);
  }

  // ---- Live preview ------------------------------------------------------------------------

  // Re-rendering goes through the host (Markdig), debounced by document size. In Edit mode
  // nothing is rendered until the preview or the outline is needed.
  function scheduleRender(delay) {
    const needed = state.mode !== 'edit' || (settings.side && settings.sideTab === 'outline');
    if (!needed) { state.previewStale = true; return; }
    clearTimeout(state.renderTimer);
    const size = state.editor ? state.editor.doc.length : state.text.length;
    const wait = delay ?? Math.min(400, 40 + Math.floor(size / 4000));
    state.renderPending = true;
    state.renderTimer = setTimeout(requestRender, wait);
  }

  function requestRender() {
    clearTimeout(state.renderTimer);
    state.renderPending = false;
    state.previewStale = false;
    post({ type: 'changed', text: currentText(), seq: ++state.renderSeq });
  }

  function onRender(msg) {
    if (msg.seq < state.shownSeq) return;
    state.shownSeq = msg.seq;
    state.tooLarge = msg.tooLarge;
    renderPreview(msg.html, false);
    notePlain(msg.plain);
    if (state.mode === 'split' && settings.sync && state.scrollLeader === 'editor' && state.editor)
      syncPreviewTo(state.editor.topLine());
    const waiters = state.renderWaiters.filter(w => w.seq <= msg.seq);
    state.renderWaiters = state.renderWaiters.filter(w => w.seq > msg.seq);
    waiters.forEach(w => w.resolve());
  }

  // Before printing or exporting: true once the preview shows the current text.
  async function readyToExport() {
    if (!state.hasDoc) return false;
    const docId = state.docId;
    await flushRender();
    if (state.docId !== docId) { toast('The document changed. Try again.', { error: true }); return false; }
    if (state.tooLarge) { toast('This document is too large to print or export.', { error: true }); return false; }
    return true;
  }

  // Resolves once the preview shows the current text, or another document is open.
  function flushRender() {
    if (!state.previewStale && !state.renderPending && state.shownSeq === state.renderSeq) return Promise.resolve();
    requestRender();
    const seq = state.renderSeq;
    return new Promise(resolve => state.renderWaiters.push({ seq, resolve }));
  }

  // ---- Scroll sync -------------------------------------------------------------------------

  // Source line → position in the preview, from the data-line attributes Markdig adds.
  function anchors() {
    if (state.anchors) return state.anchors;
    const base = ui.preview.getBoundingClientRect().top - ui.preview.scrollTop;
    const list = [{ line: 0, top: 0 }];
    let lastLine = -1, lastTop = 0;
    for (const el of ui.content.querySelectorAll('[data-line]')) {
      const line = +el.getAttribute('data-line');
      if (line <= lastLine) continue;
      const top = el.getBoundingClientRect().top - base;
      if (top < lastTop) continue;
      list.push({ line, top });
      lastLine = line;
      lastTop = top;
    }
    const lines = state.editor ? state.editor.doc.lines : state.text.split('\n').length;
    list.push({ line: Math.max(lines, lastLine + 1), top: Math.max(ui.preview.scrollHeight - ui.preview.clientHeight, lastTop) });
    return (state.anchors = list);
  }

  let previewLock = 0, editorLock = 0;

  function syncPreviewTo(line) {
    if (line == null) return;
    const l = line - 1; // 0-based, like data-line
    const a = anchors();
    let i = 0;
    while (i < a.length - 2 && a[i + 1].line <= l) i++;
    const p = a[i], q = a[i + 1];
    const t = q.line > p.line ? (l - p.line) / (q.line - p.line) : 0;
    previewLock = performance.now() + 120;
    ui.preview.scrollTop = p.top + (q.top - p.top) * Math.min(Math.max(t, 0), 1) - 8;
  }

  function previewTopLine() {
    if (!ui.content.childNodes.length) return null;
    const a = anchors();
    const y = ui.preview.scrollTop + 8;
    let i = 0;
    while (i < a.length - 2 && a[i + 1].top <= y) i++;
    const p = a[i], q = a[i + 1];
    const t = q.top > p.top ? (y - p.top) / (q.top - p.top) : 0;
    return p.line + (q.line - p.line) * Math.min(Math.max(t, 0), 1) + 1;
  }

  function onEditorScroll() {
    if (state.mode !== 'split' || !settings.sync || state.scrollLeader !== 'editor' || performance.now() < editorLock) return;
    syncPreviewTo(state.editor.topLine());
  }

  function onPreviewScroll() {
    scheduleActiveHeading();
    if (state.mode !== 'split' || !settings.sync || state.scrollLeader !== 'preview' || performance.now() < previewLock || !state.editor) return;
    const line = previewTopLine();
    if (line == null) return;
    editorLock = performance.now() + 120;
    state.editor.scrollToLine(line);
  }

  ui.preview.addEventListener('scroll', onPreviewScroll, { passive: true });
  for (const ev of ['wheel', 'pointerdown', 'keydown']) ui.preview.addEventListener(ev, () => { state.scrollLeader = 'preview'; }, { passive: true, capture: true });
  new ResizeObserver(() => { state.anchors = null; }).observe(ui.content);

  // ---- Outline -----------------------------------------------------------------------------

  let outlineQueued = false, activeQueued = false;

  function scheduleOutline() {
    if (outlineQueued) return;
    outlineQueued = true;
    requestAnimationFrame(() => { outlineQueued = false; renderOutline(); });
  }

  function renderOutline() {
    if (!settings.side || settings.sideTab !== 'outline') return;
    const heads = ui.content.querySelectorAll('h1, h2, h3, h4, h5, h6');
    if (!heads.length) {
      const note = document.createElement('div');
      note.className = 'lf-tree-note';
      note.textContent = state.hasDoc ? 'No headings in this document.' : 'Open a document to see its outline.';
      ui.outline.replaceChildren(note);
      return;
    }
    const min = [...heads].reduce((m, h) => Math.min(m, +h.tagName[1]), 6);
    const items = [...heads].map(h => {
      const level = +h.tagName[1];
      const a = document.createElement('a');
      a.className = 'lf-ol-item l' + (level - min + 1);
      a.style.paddingLeft = (8 + (level - min) * 14) + 'px';
      a.textContent = h.textContent.trim() || '(empty heading)';
      a.title = a.textContent;
      a.tabIndex = 0;
      a.dataset.line = h.getAttribute('data-line') ?? '';
      a.addEventListener('click', () => goToHeading(h));
      a.addEventListener('keydown', e => { if (e.key === 'Enter') goToHeading(h); });
      return a;
    });
    const list = document.createDocumentFragment();
    for (const item of items) list.append(item);
    ui.outline.replaceChildren(list);
    updateActiveHeading();
  }

  function goToHeading(h) {
    const line = h.getAttribute('data-line');
    if (state.mode !== 'read' && state.editor && line != null) {
      state.scrollLeader = 'editor';
      state.editor.goToLine(+line + 1);
      if (state.mode === 'split') requestAnimationFrame(() => syncPreviewTo(+line + 1));
    } else {
      state.scrollLeader = 'preview';
      ui.preview.scrollTop = h.getBoundingClientRect().top - ui.preview.getBoundingClientRect().top + ui.preview.scrollTop - 12;
      h.classList.remove('lf-flash');
      void h.offsetWidth;
      h.classList.add('lf-flash');
    }
  }

  function scheduleActiveHeading() {
    if (activeQueued || !settings.side || settings.sideTab !== 'outline') return;
    activeQueued = true;
    requestAnimationFrame(() => { activeQueued = false; updateActiveHeading(); });
  }

  function updateActiveHeading() {
    const items = ui.outline.querySelectorAll('.lf-ol-item');
    if (!items.length) return;
    let line;
    if (state.mode === 'edit' && state.editor) line = state.editor.cursorInfo().line - 1;
    else line = (previewTopLine() ?? 1) - 0.5;
    let active = null;
    for (const item of items) {
      if (item.dataset.line !== '' && +item.dataset.line <= line) active = item;
    }
    items.forEach(i => i.classList.toggle('active', i === active));
  }

  // ---- Sidebar and folder tree -------------------------------------------------------------

  function setSide(open, tab) {
    if (tab) settings.sideTab = tab;
    settings.side = open;
    saveSettings();
    ui.side.hidden = !open;
    ui.sideResizer.hidden = !open;
    ui.btnSide.classList.toggle('on', open);
    ui.sideTabs.querySelectorAll('button').forEach(b => b.setAttribute('aria-selected', String(b.dataset.tab === settings.sideTab)));
    ui.files.hidden = settings.sideTab !== 'files';
    ui.outline.hidden = settings.sideTab !== 'outline';
    if (open && settings.sideTab === 'outline') {
      if (state.previewStale) scheduleRender(0);
      renderOutline();
    }
    if (open && settings.sideTab === 'files') setupTree();
  }

  function toggleSideTab(tab) {
    if (settings.side && settings.sideTab === tab) setSide(false);
    else setSide(true, tab);
  }

  const sameFile = (a, b) => !!a && !!b && a.toLowerCase() === b.toLowerCase();
  const inside = (path, dir) => !!path && !!dir && path.toLowerCase().startsWith(dir.toLowerCase().replace(/[\\/]+$/, '') + '\\');
  const parentDir = p => p.replace(/[\\/][^\\/]*$/, '') || p;
  const baseName = p => p.replace(/[\\/]+$/, '').split(/[\\/]/).pop() || p;

  // The tree shows the folder opened with "Open folder" while the document is inside it,
  // otherwise the document's own folder.
  function treeRootFor() {
    if (state.tree.forced) return state.tree.forced;
    const docPath = state.doc && state.doc.path;
    if (settings.root && (!docPath || inside(docPath, settings.root))) return settings.root;
    return state.doc && state.doc.dir || settings.root;
  }

  function setupTree() {
    if (!settings.side || settings.sideTab !== 'files') { state.tree.root = treeRootFor(); return; }
    const root = treeRootFor();
    const t = state.tree;
    if (root !== t.root) {
      t.root = root;
      t.lists.clear();
      t.expanded = new Set();
    }
    // Show where the open document is.
    const docPath = state.doc && state.doc.path;
    if (root && docPath && inside(docPath, root)) {
      for (let d = parentDir(docPath); inside(d, root); d = parentDir(d)) t.expanded.add(d.toLowerCase());
    }
    ui.rootName.textContent = root ? baseName(root) : 'No folder';
    ui.rootName.title = root || '';
    ui.btnNewFile.disabled = ui.btnNewFolder.disabled = !root;
    if (!root) {
      const note = document.createElement('div');
      note.className = 'lf-tree-note';
      note.textContent = 'Open a folder to browse its Markdown files.';
      ui.tree.replaceChildren(note);
      return;
    }
    requestList(root);
    for (const dir of t.expanded) if (!t.lists.has(dir)) requestList(dir, true);
    renderTree();
  }

  function requestList(dir, isKey) {
    const key = isKey ? dir : dir.toLowerCase();
    const req = ++state.tree.req;
    state.tree.pending.set(req, key);
    post({ type: 'list', dir: isKey ? realPath(dir) : dir, req });
  }

  // Expanded folders are kept lowercased; this finds a folder's real path from the lists.
  const realPaths = new Map();
  const realPath = key => realPaths.get(key) || key;

  function onList(msg) {
    const key = state.tree.pending.get(msg.req) ?? msg.dir.toLowerCase();
    state.tree.pending.delete(msg.req);
    realPaths.set(msg.dir.toLowerCase(), msg.dir);
    state.tree.lists.set(key, msg.error ? { error: msg.error } : msg.entries);
    for (const e of msg.entries || []) if (e.dir) realPaths.set(e.path.toLowerCase(), e.path);
    renderTree();
  }

  function refreshTree() {
    const t = state.tree;
    if (!t.root || !settings.side || settings.sideTab !== 'files') return;
    requestList(t.root);
    for (const dir of t.expanded) requestList(dir, true);
  }

  let editingRow = null;

  function renderTree() {
    if (editingRow) return;
    const t = state.tree;
    if (!t.root) return;
    const rows = [];
    const add = (dir, depth) => {
      const list = t.lists.get(dir.toLowerCase());
      if (!list) {
        if (depth === 0) rows.push(note('Loading…'));
        return;
      }
      if (list.error) { rows.push(note(list.error, true, depth)); return; }
      if (!list.length && depth === 0) rows.push(note('No Markdown files here.'));
      for (const entry of list) {
        rows.push(treeRow(entry, depth));
        if (entry.dir && t.expanded.has(entry.path.toLowerCase())) add(entry.path, depth + 1);
      }
    };
    const note = (text, error, depth = 0) => {
      const d = document.createElement('div');
      d.className = 'lf-tree-note' + (error ? ' error' : '');
      d.style.paddingLeft = (10 + depth * 14) + 'px';
      d.textContent = text;
      return d;
    };
    add(t.root, 0);
    const scroll = ui.tree.scrollTop;
    ui.tree.replaceChildren(...rows);
    ui.tree.scrollTop = scroll;
  }

  function treeRow(entry, depth) {
    const row = document.createElement('div');
    row.className = 'lf-row';
    row.setAttribute('role', 'treeitem');
    row.tabIndex = -1;
    row.style.paddingLeft = (4 + depth * 14) + 'px';
    row.dataset.path = entry.path;
    row.title = entry.path;
    const expanded = entry.dir && state.tree.expanded.has(entry.path.toLowerCase());
    const chev = document.createElement('span');
    chev.className = 'lf-chev';
    if (entry.dir) chev.textContent = String.fromCodePoint(expanded ? G.down : G.right);
    const ico = document.createElement('span');
    ico.className = 'lf-ico';
    ico.textContent = String.fromCodePoint(entry.dir ? G.folder : G.doc);
    const label = document.createElement('span');
    label.className = 'lf-label';
    label.textContent = entry.name;
    row.append(chev, ico, label);
    if (entry.dir) row.setAttribute('aria-expanded', String(expanded));
    if (!entry.dir && state.doc && sameFile(entry.path, state.doc.path)) row.classList.add('current');
    row.addEventListener('click', () => activateEntry(entry));
    row.addEventListener('keydown', e => treeKey(e, entry, row));
    row.addEventListener('contextmenu', e => {
      e.preventDefault();
      row.focus();
      treeMenu(entry, e.clientX, e.clientY);
    });
    return row;
  }

  function activateEntry(entry) {
    if (entry.dir) {
      const key = entry.path.toLowerCase();
      if (state.tree.expanded.has(key)) state.tree.expanded.delete(key);
      else {
        state.tree.expanded.add(key);
        requestList(entry.path);
      }
      renderTree();
      focusRow(entry.path);
    } else {
      post({ type: 'open', path: entry.path });
    }
  }

  function focusRow(path) {
    const row = [...ui.tree.querySelectorAll('.lf-row')].find(r => r.dataset.path === path);
    if (row) row.focus();
  }

  function treeKey(e, entry, row) {
    const rows = [...ui.tree.querySelectorAll('.lf-row')];
    const i = rows.indexOf(row);
    if (e.key === 'ArrowDown' && rows[i + 1]) { rows[i + 1].focus(); e.preventDefault(); }
    else if (e.key === 'ArrowUp' && rows[i - 1]) { rows[i - 1].focus(); e.preventDefault(); }
    else if (e.key === 'Enter') { activateEntry(entry); e.preventDefault(); }
    else if (e.key === 'ArrowRight' && entry.dir && !state.tree.expanded.has(entry.path.toLowerCase())) activateEntry(entry);
    else if (e.key === 'ArrowLeft' && entry.dir && state.tree.expanded.has(entry.path.toLowerCase())) activateEntry(entry);
    else if (e.key === 'F2') { startRename(entry); e.preventDefault(); }
    else if (e.key === 'Delete') { post({ type: 'fs', op: 'delete', path: entry.path }); e.preventDefault(); }
  }

  function markTreeCurrent() {
    ui.tree.querySelectorAll('.lf-row').forEach(r => r.classList.toggle('current', !!state.doc && sameFile(r.dataset.path, state.doc.path)));
  }

  function treeMenu(entry, x, y) {
    const dir = entry.dir ? entry.path : parentDir(entry.path);
    const items = [];
    if (!entry.dir) {
      items.push({ label: 'Open', run: () => post({ type: 'open', path: entry.path }) });
      items.push({ label: 'Open in new window', icon: G.newWindow, run: () => post({ type: 'cmd', name: 'newWindow', path: entry.path }) });
      items.push('-');
    }
    items.push({ label: 'New file', icon: G.add, run: () => startCreate(dir, 'newFile') });
    items.push({ label: 'New folder', icon: G.newFolder, run: () => startCreate(dir, 'newFolder') });
    items.push('-');
    items.push({ label: 'Rename', icon: G.rename, key: 'F2', run: () => startRename(entry) });
    items.push({ label: 'Delete', icon: G.del, key: 'Del', run: () => post({ type: 'fs', op: 'delete', path: entry.path }) });
    items.push('-');
    items.push({ label: 'Copy path', icon: G.copy, run: () => navigator.clipboard.writeText(entry.path).catch(() => { }) });
    items.push({ label: 'Show in File Explorer', run: () => post({ type: 'cmd', name: 'reveal', path: entry.path }) });
    openMenu(items, { x, y });
  }

  // Inline name box for rename / new file / new folder.
  function nameInput(row, value, selectEnd, onDone, acceptUnchanged = false) {
    const label = row.querySelector('.lf-label');
    const input = document.createElement('input');
    input.value = value;
    input.spellcheck = false;
    label.replaceWith(input);
    editingRow = row;
    input.focus();
    input.setSelectionRange(0, selectEnd);
    let done = false;
    const finish = commit => {
      if (done) return;
      done = true;
      editingRow = null;
      const v = input.value.trim();
      if (commit && v && (acceptUnchanged || v !== value)) onDone(v);
      renderTree();
    };
    input.addEventListener('keydown', e => {
      e.stopPropagation();
      if (e.key === 'Enter') finish(true);
      else if (e.key === 'Escape') finish(false);
    });
    input.addEventListener('blur', () => finish(true));
    input.addEventListener('click', e => e.stopPropagation());
  }

  function startRename(entry) {
    const row = [...ui.tree.querySelectorAll('.lf-row')].find(r => r.dataset.path === entry.path);
    if (!row) return;
    const dot = entry.dir ? -1 : entry.name.lastIndexOf('.');
    nameInput(row, entry.name, dot > 0 ? dot : entry.name.length, name => post({ type: 'fs', op: 'rename', path: entry.path, name }));
  }

  function startCreate(dir, op) {
    if (!dir) return;
    if (!settings.side || settings.sideTab !== 'files') setSide(true, 'files');
    const t = state.tree;
    const key = dir.toLowerCase();
    if (key !== (t.root || '').toLowerCase() && !t.expanded.has(key)) {
      t.expanded.add(key);
      requestList(dir);
    }
    renderTree();
    // A temporary row at the top of the folder's entries.
    const depth = t.root && key !== t.root.toLowerCase() ? dir.slice(t.root.length).split(/[\\/]/).filter(Boolean).length : 0;
    const row = treeRow({ name: '', path: dir + '\\', dir: op === 'newFolder' }, depth);
    const parentRow = [...ui.tree.querySelectorAll('.lf-row')].find(r => sameFile(r.dataset.path, dir));
    if (parentRow) parentRow.after(row); else ui.tree.prepend(row);
    const initial = op === 'newFile' ? 'Untitled.md' : 'New folder';
    nameInput(row, initial, op === 'newFile' ? initial.length - 3 : initial.length, name => post({ type: 'fs', op, path: dir, name }), true);
  }

  function onFsDone(msg) {
    if (msg.from) {
      // Renamed or deleted folders: forget their expanded state.
      const from = msg.from.toLowerCase();
      for (const d of [...state.tree.expanded]) if (d === from || d.startsWith(from + '\\')) state.tree.expanded.delete(d);
    }
    refreshTree();
    if (msg.path) setTimeout(() => focusRow(msg.path), 150);
  }

  // ---- Editor commands ---------------------------------------------------------------------

  function editorRun(name) {
    if (!state.editor) return;
    state.editor.run(name);
  }

  let tableSent = null;
  function formatTable() {
    if (!state.editor) return;
    const t = state.editor.tableAtCursor();
    if (!t) { toast('Put the cursor in a table to format it.'); return; }
    tableSent = t;
    post({ type: 'formatTable', from: t.from, to: t.to, lines: t.lines });
  }

  function buildTools() {
    const items = [
      { title: 'Bold (Ctrl+B)', text: 'B', style: 'font-weight:700', run: () => editorRun('bold') },
      { title: 'Italic (Ctrl+I)', text: 'I', style: 'font-style:italic;font-family:Georgia,serif;font-size:15px', run: () => editorRun('italic') },
      { title: 'Strikethrough (Ctrl+Shift+X)', svg: SVG.strike, run: () => editorRun('strike') },
      { title: 'Heading', text: 'H', style: 'font-weight:600', run: e => headingMenu(e.currentTarget) },
      '-',
      { title: 'Link (Ctrl+K)', glyph: G.link, run: () => editorRun('link') },
      { title: 'Image', glyph: G.picture, run: () => post({ type: 'cmd', name: 'insertImage' }) },
      { title: 'Inline code (Ctrl+`)', glyph: G.code, run: () => editorRun('code') },
      { title: 'Code block (Ctrl+Shift+`)', svg: SVG.codeBlock, run: () => editorRun('codeBlock') },
      '-',
      { title: 'Bulleted list (Ctrl+Shift+8)', glyph: G.bullets, run: () => editorRun('ul') },
      { title: 'Numbered list (Ctrl+Shift+7)', svg: SVG.ol, run: () => editorRun('ol') },
      { title: 'Task list (Ctrl+Shift+9)', svg: SVG.task, run: () => editorRun('task') },
      { title: 'Quote (Ctrl+Shift+.)', svg: SVG.quote, run: () => editorRun('quote') },
      { title: 'Table', svg: SVG.table, run: e => tableMenu(e.currentTarget) },
      '-',
      { title: 'Find and replace (Ctrl+F)', glyph: G.search, run: () => state.editor && state.editor.openSearch() },
    ];
    const nodes = items.map(item => {
      if (item === '-') {
        const s = document.createElement('span');
        s.className = 'lf-sep';
        return s;
      }
      const b = document.createElement('button');
      b.title = item.title;
      b.setAttribute('aria-label', item.title);
      if (item.text) {
        const span = document.createElement('span');
        span.className = 'lf-t';
        span.textContent = item.text;
        span.style.cssText = item.style || '';
        b.append(span);
      } else if (item.glyph) b.append(glyph(item.glyph));
      else b.append(svg(item.svg));
      // Keep the editor's selection: don't take focus on mouse down.
      b.addEventListener('mousedown', e => e.preventDefault());
      b.addEventListener('click', item.run);
      return b;
    });
    ui.tools.replaceChildren(...nodes);
  }

  function headingMenu(anchor) {
    const items = [1, 2, 3, 4, 5, 6].map(n => ({ label: 'Heading ' + n, key: 'Ctrl+' + n, run: () => editorRun('h' + n) }));
    items.push('-', { label: 'Normal text', run: () => editorRun('paragraph') });
    openMenu(items, { anchor });
  }

  function tableMenu(anchor) {
    openMenu([
      { label: 'Insert table', run: () => editorRun('table') },
      { label: 'Format table', key: 'Alt+Shift+F', run: formatTable },
      '-',
      { label: 'Horizontal rule', run: () => editorRun('rule') },
    ], { anchor });
  }

  // ---- Status bar --------------------------------------------------------------------------

  let cursorQueued = false;
  function updateCursor() {
    cursorQueued = false;
    if (!state.editor || state.mode === 'read') return;
    const c = state.editor.cursorInfo();
    let text = `Ln ${c.line}, Col ${c.col}`;
    if (c.cursors > 1) text += ` (${c.cursors} cursors)`;
    else if (c.selected) text += ` (${c.selected.toLocaleString('en-US')} selected)`;
    ui.pos.textContent = text;
    if (state.mode === 'edit') scheduleActiveHeading();
  }

  let wordsTimer = 0;
  function scheduleWords() {
    clearTimeout(wordsTimer);
    wordsTimer = setTimeout(updateWords, 400);
  }

  function updateWords() {
    const text = currentText();
    const words = (text.match(/[\p{L}\p{N}]+(?:['’][\p{L}]+)*/gu) || []).length;
    const minutes = Math.max(1, Math.round(words / 230));
    ui.words.textContent = `${words.toLocaleString('en-US')} ${words === 1 ? 'word' : 'words'} · ${minutes} min read`;
  }

  function updateStatusFormat() {
    ui.encoding.textContent = state.doc?.encoding || 'UTF-8';
    ui.eol.textContent = state.doc?.eol || 'CRLF';
  }

  function setFormat(encoding, eol) {
    if (!state.doc) return;
    if (encoding === state.doc.encoding && eol === state.doc.eol) return;
    state.doc.encoding = encoding;
    state.doc.eol = eol;
    updateStatusFormat();
    post({ type: 'format', encoding, eol });
    state.forcedDirty = true;
    updateDirty();
  }

  ui.encoding.addEventListener('click', () => {
    const list = ['UTF-8', 'UTF-8 with BOM', 'UTF-16 LE', 'UTF-16 BE', 'Windows-1252'];
    openMenu(list.map(e => ({ label: e, checked: state.doc?.encoding === e, run: () => setFormat(e, state.doc.eol) })),
      { anchor: ui.encoding, above: true });
  });
  ui.eol.addEventListener('click', () => {
    openMenu([
      { label: 'CRLF (Windows)', checked: state.doc?.eol === 'CRLF', run: () => setFormat(state.doc.encoding, 'CRLF') },
      { label: 'LF (Unix, macOS)', checked: state.doc?.eol === 'LF', run: () => setFormat(state.doc.encoding, 'LF') },
    ], { anchor: ui.eol, above: true });
  });

  // ---- Menus -------------------------------------------------------------------------------

  let openMenus = [];

  function closeMenus() {
    openMenus.forEach(m => m.remove());
    openMenus = [];
  }

  // items: { label, key, icon, checked, disabled, run, sub: () => items } or '-'.
  function openMenu(items, { anchor, x, y, above = false, level = 0 } = {}) {
    if (level === 0) closeMenus();
    else { openMenus.slice(level).forEach(m => m.remove()); openMenus = openMenus.slice(0, level); }
    const menu = document.createElement('div');
    menu.className = 'lf-menu';
    menu.setAttribute('role', 'menu');
    for (const item of items) {
      if (item === '-') { menu.append(document.createElement('hr')); continue; }
      if (item.note) {
        const d = document.createElement('div');
        d.className = 'lf-mi-note';
        d.textContent = item.note;
        menu.append(d);
        continue;
      }
      const b = document.createElement('button');
      b.setAttribute('role', item.checked !== undefined ? 'menuitemcheckbox' : 'menuitem');
      if (item.checked !== undefined) b.setAttribute('aria-checked', String(!!item.checked));
      b.disabled = !!item.disabled;
      const icon = document.createElement('span');
      icon.className = 'lf-mi-icon';
      if (item.checked) icon.textContent = String.fromCodePoint(G.check);
      else if (item.icon) icon.textContent = String.fromCodePoint(item.icon);
      const label = document.createElement('span');
      label.className = 'lf-mi-label';
      label.textContent = item.label;
      if (item.title) b.title = item.title;
      b.append(icon, label);
      if (item.key) {
        const k = document.createElement('span');
        k.className = 'lf-mi-key';
        k.textContent = item.key;
        b.append(k);
      }
      if (item.sub) {
        const s = document.createElement('span');
        s.className = 'lf-mi-sub';
        s.textContent = String.fromCodePoint(G.right);
        b.append(s);
        const show = () => openMenu(item.sub(), { anchor: b, side: true, level: level + 1 });
        b.addEventListener('click', show);
        b.addEventListener('mouseenter', () => { clearTimeout(b._t); b._t = setTimeout(show, 150); });
        b.addEventListener('mouseleave', () => clearTimeout(b._t));
      } else {
        b.addEventListener('mouseenter', () => { if (openMenus.length > level + 1) { openMenus.slice(level + 1).forEach(m => m.remove()); openMenus = openMenus.slice(0, level + 1); } });
        b.addEventListener('click', () => { closeMenus(); restoreFocus(); item.run && item.run(); });
      }
      menu.append(b);
    }
    menu.addEventListener('keydown', menuKey);
    document.body.append(menu);
    openMenus.push(menu);

    const r = menu.getBoundingClientRect();
    let left, top;
    if (anchor) {
      const a = anchor.getBoundingClientRect();
      if (level > 0) { left = a.right + 2; top = a.top - 5; if (left + r.width > innerWidth - 4) left = a.left - r.width - 2; }
      else { left = Math.min(a.left, innerWidth - r.width - 6); top = above ? a.top - r.height - 4 : a.bottom + 4; }
    } else { left = x; top = y; }
    left = Math.max(4, Math.min(left, innerWidth - r.width - 4));
    top = Math.max(4, Math.min(top, innerHeight - r.height - 4));
    menu.style.left = left + 'px';
    menu.style.top = top + 'px';
    if (level === 0) state.lastFocus = document.activeElement;
    const first = menu.querySelector('button:not(:disabled)');
    if (first && (level > 0 || !anchor || anchor === ui.btnMore)) first.focus({ preventScroll: true });
    return menu;
  }

  function menuKey(e) {
    const buttons = [...e.currentTarget.querySelectorAll('button:not(:disabled)')];
    const i = buttons.indexOf(document.activeElement);
    if (e.key === 'ArrowDown') { (buttons[i + 1] || buttons[0]).focus(); e.preventDefault(); }
    else if (e.key === 'ArrowUp') { (buttons[i - 1] || buttons[buttons.length - 1]).focus(); e.preventDefault(); }
    else if (e.key === 'ArrowRight' && document.activeElement?.querySelector('.lf-mi-sub')) document.activeElement.click();
    else if (e.key === 'ArrowLeft' && openMenus.length > 1) { const m = openMenus.pop(); m.remove(); openMenus[openMenus.length - 1].querySelector('button')?.focus(); }
    else if (e.key === 'Escape') { closeMenus(); restoreFocus(); e.preventDefault(); }
  }

  function restoreFocus() {
    const f = state.lastFocus;
    state.lastFocus = null;
    if (f && document.contains(f) && f !== document.body) f.focus({ preventScroll: true });
    else if (state.mode !== 'read' && state.editor) state.editor.focus();
  }

  document.addEventListener('pointerdown', e => {
    if (openMenus.length && !openMenus.some(m => m.contains(e.target))) closeMenus();
  }, true);
  window.addEventListener('blur', closeMenus);
  window.addEventListener('resize', closeMenus);

  function mainMenu() {
    const hasDoc = state.hasDoc;
    const recentItems = () => {
      if (!state.recent.length) return [{ note: 'No recent files' }];
      return [
        ...state.recent.map(r => ({ label: r.name, title: r.path, run: () => post({ type: 'open', path: r.path }) })),
        '-',
        { label: 'Clear recent files', run: () => post({ type: 'cmd', name: 'clearRecent' }) },
      ];
    };
    openMenu([
      { label: 'New', icon: G.add, key: 'Ctrl+N', run: () => post({ type: 'cmd', name: 'new' }) },
      { label: 'New window', icon: G.newWindow, key: 'Ctrl+Shift+N', run: () => post({ type: 'cmd', name: 'newWindow' }) },
      { label: 'Open…', icon: G.open, key: 'Ctrl+O', run: () => post({ type: 'cmd', name: 'open' }) },
      { label: 'Open folder…', icon: G.openFolder, run: () => post({ type: 'cmd', name: 'openFolder' }) },
      { label: 'Open recent', icon: G.recent, sub: recentItems },
      '-',
      { label: 'Save', icon: G.save, key: 'Ctrl+S', disabled: !hasDoc, run: () => save(false) },
      { label: 'Save as…', key: 'Ctrl+Shift+S', disabled: !hasDoc, run: () => save(true) },
      '-',
      { label: 'Export to PDF…', icon: G.pdf, disabled: !hasDoc, run: exportPdf },
      { label: 'Export to HTML…', icon: G.globe, disabled: !hasDoc, run: exportHtml },
      { label: 'Print…', icon: G.print, key: 'Ctrl+P', disabled: !hasDoc, run: print },
      '-',
      { label: 'Word wrap', key: 'Alt+Z', checked: settings.wrap, run: () => toggleSetting('wrap') },
      { label: 'Line numbers', checked: settings.lineNumbers, run: () => toggleSetting('lineNumbers') },
      {
        label: `Spell check (${spellLanguage()})`, checked: settings.spell, run: () => toggleSetting('spell'),
        title: "Uses Windows' spell checker, which checks in the Windows display language.",
      },
      { label: 'Sync scrolling', checked: settings.sync, run: () => toggleSetting('sync') },
      '-',
      { label: 'Show in File Explorer', disabled: !state.doc?.path, run: () => post({ type: 'cmd', name: 'reveal', path: state.doc.path }) },
      { label: 'Keyboard shortcuts', icon: G.keyboard, key: 'F1', run: showShortcuts },
      { label: 'About Leaf Markdown', icon: G.info, run: showAbout },
    ], { anchor: ui.btnMore });
  }

  // The spell checker's language: WebView2 uses the Windows display language.
  function spellLanguage() {
    const tag = navigator.language || 'en';
    try { return new Intl.DisplayNames(['en'], { type: 'language' }).of(tag.split('-')[0]) || tag; }
    catch { return tag; }
  }

  function toggleSetting(name) {
    settings[name] = !settings[name];
    saveSettings();
    if (!state.editor) return;
    if (name === 'wrap') state.editor.setWrap(settings.wrap);
    if (name === 'lineNumbers') state.editor.setLineNumbers(settings.lineNumbers);
    if (name === 'spell') state.editor.setSpellcheck(settings.spell);
    if (name === 'sync' && settings.sync && state.mode === 'split') syncPreviewTo(state.editor.topLine());
  }

  // ---- Banner, toast, dialogs --------------------------------------------------------------

  function showBanner(text, actions) {
    const msg = document.createElement('span');
    msg.textContent = text;
    const spacer = document.createElement('span');
    spacer.className = 'lf-spacer';
    const buttons = actions.map(a => {
      const b = document.createElement('button');
      b.className = 'lf-btn' + (a.primary ? ' primary' : '');
      b.textContent = a.label;
      b.addEventListener('click', () => { hideBanner(); a.run(); });
      return b;
    });
    ui.banner.replaceChildren(msg, spacer, ...buttons);
    ui.banner.hidden = false;
  }

  function hideBanner() { ui.banner.hidden = true; }

  let toastTimer = 0;
  function toast(text, { error = false, action } = {}) {
    clearTimeout(toastTimer);
    const span = document.createElement('span');
    span.textContent = text;
    const parts = [span];
    if (action) {
      const b = document.createElement('button');
      b.textContent = action.label;
      b.addEventListener('click', () => { ui.toast.hidden = true; action.run(); });
      parts.push(b);
    }
    ui.toast.replaceChildren(...parts);
    ui.toast.classList.toggle('error', error);
    ui.toast.hidden = false;
    toastTimer = setTimeout(() => { ui.toast.hidden = true; }, error || action ? 7000 : 3500);
  }

  function openDialog(nodes) {
    closeMenus();
    state.lastFocus = document.activeElement;
    const buttons = document.createElement('div');
    buttons.className = 'lf-dialog-buttons';
    const ok = document.createElement('button');
    ok.className = 'lf-btn primary';
    ok.textContent = 'Close';
    ok.addEventListener('click', closeDialog);
    buttons.append(ok);
    ui.dialog.replaceChildren(...nodes, buttons);
    ui.dialogLayer.hidden = false;
    ok.focus();
  }

  function closeDialog() {
    if (ui.dialogLayer.hidden) return;
    ui.dialogLayer.hidden = true;
    restoreFocus();
  }

  ui.dialogLayer.addEventListener('pointerdown', e => { if (e.target === ui.dialogLayer) closeDialog(); });

  const el = (tag, text, cls) => {
    const e = document.createElement(tag);
    if (text != null) e.textContent = text;
    if (cls) e.className = cls;
    return e;
  };
  const link = (text, href) => { const a = el('a', text); a.href = href; return a; };

  function showAbout() {
    const p1 = el('p', 'A fast Markdown reader and editor for Windows. Offline, private, no accounts.');
    const free = el('p', null, 'lf-free');
    free.append('💸 Leaf is free and open source. If you paid for it, you were scammed: the official download is only at ',
      link('github.com/VitomDev', 'https://github.com/VitomDev/Leaf-Markdown'), '.');
    const p2 = el('p');
    p2.append('MIT License © VitomDev. The names and logos are not covered by the license. Built with Markdig, CodeMirror, highlight.js and github-markdown-css.');
    openDialog([el('h2', 'Leaf Markdown ' + state.version), p1, free, p2]);
  }

  function showShortcuts() {
    const groups = [
      ['Files', [
        ['Ctrl+N', 'New document'], ['Ctrl+Shift+N', 'New window'], ['Ctrl+O', 'Open'], ['Ctrl+S', 'Save'],
        ['Ctrl+Shift+S', 'Save as'], ['Ctrl+P', 'Print'], ['F5', 'Reload from disk'], ['Ctrl+W', 'Close window'],
      ]],
      ['View', [
        ['Ctrl+E', 'Switch between reading and editing'], ['Ctrl+Shift+E', 'Files sidebar'], ['Ctrl+Shift+O', 'Outline'],
        ['Ctrl+F', 'Find (Find and replace while editing)'], ['Ctrl+mouse wheel', 'Zoom (Ctrl+0 resets)'], ['Alt+Z', 'Word wrap'],
      ]],
      ['Editing', [
        ['Ctrl+B / Ctrl+I', 'Bold / italic'], ['Ctrl+Shift+X', 'Strikethrough'], ['Ctrl+K', 'Link'],
        ['Ctrl+` / Ctrl+Shift+`', 'Inline code / code block'], ['Ctrl+1 … Ctrl+6', 'Heading level'],
        ['Ctrl+Shift+7 / 8 / 9', 'Numbered / bulleted / task list'], ['Ctrl+Shift+.', 'Quote'],
        ['Tab / Shift+Tab', 'Indent list item, or next / previous table cell'], ['Alt+Shift+F', 'Format the table'],
        ['Ctrl+D', 'Select next occurrence'], ['Ctrl+click', 'Add a cursor'], ['Alt+drag', 'Select a column'], ['Ctrl+G', 'Go to line'],
        ['Ctrl+V', 'Paste images (saved next to the document)'],
      ]],
    ];
    const nodes = [el('h2', 'Keyboard shortcuts')];
    for (const [title, rows] of groups) {
      nodes.push(el('h3', title));
      const table = document.createElement('table');
      for (const [key, what] of rows) {
        const tr = document.createElement('tr');
        tr.append(el('td', key), el('td', what));
        table.append(tr);
      }
      nodes.push(table);
    }
    openDialog(nodes);
  }

  // ---- Save, print, export -----------------------------------------------------------------

  // req: the host's number for the save, when it's the one asking.
  function save(saveAs, req) {
    if (!state.hasDoc) return;
    const gen = ++state.saveGen;
    state.pendingSaves.set(gen, state.editor ? state.editor.doc : null);
    post({ type: 'save', text: currentText(), saveAs, gen, ...(req && { req }) });
  }

  function onSaved(msg) {
    if (msg.gen) {
      const savedDoc = state.pendingSaves.get(msg.gen);
      state.pendingSaves.clear();
      if (state.editor && savedDoc) state.savedDoc = savedDoc;
      state.forcedDirty = false;
    } else {
      // Saved from the host's copy while the page didn't answer: what's here may be newer.
      state.forcedDirty = currentText() !== msg.copy;
      if (state.editor && !state.forcedDirty) state.savedDoc = state.editor.doc;
    }
    setDocInfo(msg);
    if (!state.editor) state.text = currentText();
    updateDirty(true);
    if (state.dirty) scheduleBackup(); // typed while saving: the host has just dropped the copy
    post({ type: 'saveDone' });
    if (msg.moved) {
      // Image paths are resolved against the new folder; the tree may need to show the new file.
      requestRender();
      setupTree();
      refreshTree();
    }
  }

  async function print() {
    if (await readyToExport()) post({ type: 'cmd', name: 'print' });
  }

  async function exportPdf() {
    if (await readyToExport()) post({ type: 'cmd', name: 'exportPdf' });
  }

  // Opened from disk, "//server/x.png" and "file:" are network or local paths. Images of the document
  // go through the host (leaf-local:); anywhere else such a path is dropped.
  const isDiskUrl = url => /^([\\/]{2}|file:|[a-z]:[\\/])/i.test(url.replace(/[\t\n\r]/g, '').trim());
  const hasDiskUrl = css => /\\/.test(css) || /(image-set|image|src)\(/i.test(css.replace(/url\([^)]*\)/gi, '')) ||
    [...css.matchAll(/url\(\s*["']?([^)]*)/gi)].some(m => isDiskUrl(m[1]));
  const LINK_ATTRS = ['src', 'href', 'xlink:href', 'background', 'poster', 'data'];
  const CSS_ATTRS = ['fill', 'stroke', 'filter', 'mask', 'clip-path', 'cursor', 'marker', 'marker-start', 'marker-mid', 'marker-end'];

  function dropDiskUrls(root) {
    for (const el of root.querySelectorAll('*')) {
      if (el.tagName !== 'A') {
        for (const name of LINK_ATTRS) if (el.hasAttribute(name) && isDiskUrl(el.getAttribute(name))) el.removeAttribute(name);
      }
      for (const name of CSS_ATTRS) if (el.hasAttribute(name) && hasDiskUrl(el.getAttribute(name))) el.removeAttribute(name);
      if (el.style) for (const name of [...el.style]) if (hasDiskUrl(el.style.getPropertyValue(name))) el.style.removeProperty(name);
    }
  }

  async function exportHtml() {
    if (!await readyToExport()) return;
    const clone = ui.content.cloneNode(true);
    clone.querySelectorAll('[data-line]').forEach(e => e.removeAttribute('data-line'));
    clone.querySelectorAll('img[data-lf-src]').forEach(img => {
      img.setAttribute('src', 'leaf-local:' + img.getAttribute('data-lf-src'));
      img.removeAttribute('data-lf-src');
    });
    dropDiskUrls(clone);
    clone.querySelectorAll('[data-lf-id]').forEach(e => {
      e.setAttribute('id', e.getAttribute('data-lf-id'));
      e.removeAttribute('data-lf-id');
    });
    clone.querySelectorAll('input[type=checkbox]').forEach(b => b.setAttribute('disabled', ''));
    const title = (state.doc?.name || 'Document').replace(/\.[^.]+$/, '');
    post({ type: 'exportHtml', body: clone.innerHTML, title });
  }

  // ---- Links, clicks, drops ----------------------------------------------------------------

  // The page never navigates: in-page anchors scroll here, every other link goes to the host.
  function onLinkClick(e) {
    const a = e.target.closest && e.target.closest('a[href]');
    if (!a) return;
    const href = a.getAttribute('href');
    e.preventDefault();
    if (href.startsWith('#')) {
      const id = decodeURIComponent(href.slice(1));
      const name = CSS.escape(id);
      const target = ui.content.querySelector(`[id="${name}"], [data-lf-id="${name}"]`) || ui.content.querySelector(`a[name="${name}"]`);
      if (target) {
        state.scrollLeader = 'preview';
        ui.preview.scrollTop = target.getBoundingClientRect().top - ui.preview.getBoundingClientRect().top + ui.preview.scrollTop - 12;
      }
      return;
    }
    if (e.type === 'click' || e.button === 1) post({ type: 'link', href });
  }

  document.addEventListener('click', onLinkClick);
  document.addEventListener('auxclick', onLinkClick);

  ui.content.addEventListener('click', e => {
    const box = e.target;
    if (!(box instanceof HTMLInputElement) || box.type !== 'checkbox' || state.mode === 'read' || !state.editor) return;
    const li = box.closest('li[data-line]');
    if (!li) return;
    e.preventDefault();
    state.editor.toggleTask(+li.getAttribute('data-line') + 1);
  });

  document.addEventListener('dragover', e => {
    if (e.dataTransfer && [...e.dataTransfer.types].includes('Files')) {
      e.preventDefault();
      e.dataTransfer.dropEffect = 'copy';
    }
  });
  document.addEventListener('drop', e => {
    if (e.defaultPrevented || !e.dataTransfer || !e.dataTransfer.files.length) return;
    e.preventDefault();
    host.postMessageWithAdditionalObjects({ type: 'drop', target: 'window' }, e.dataTransfer.files);
  });

  // ---- Resizing panes ----------------------------------------------------------------------

  function dragResizer(resizer, onMove) {
    resizer.addEventListener('pointerdown', e => {
      e.preventDefault();
      resizer.setPointerCapture(e.pointerId);
      resizer.classList.add('dragging');
      const move = ev => onMove(ev);
      const up = () => {
        resizer.classList.remove('dragging');
        resizer.removeEventListener('pointermove', move);
        resizer.removeEventListener('pointerup', up);
        state.anchors = null;
        saveSettings();
      };
      resizer.addEventListener('pointermove', move);
      resizer.addEventListener('pointerup', up);
    });
  }

  dragResizer(ui.sideResizer, e => {
    settings.sideW = Math.round(Math.max(160, Math.min(e.clientX, innerWidth * 0.6)));
    applyLayoutSettings();
  });
  dragResizer(ui.splitResizer, e => {
    const left = ui.editor.getBoundingClientRect().left;
    const total = ui.preview.getBoundingClientRect().right - left;
    settings.split = Math.max(0.2, Math.min(0.8, (e.clientX - left) / total));
    applyLayoutSettings();
  });

  // ---- UI wiring ---------------------------------------------------------------------------

  ui.btnSide.addEventListener('click', () => setSide(!settings.side));
  ui.btnMore.addEventListener('click', mainMenu);
  ui.modes.addEventListener('click', e => {
    const b = e.target.closest('button[data-mode]');
    if (b && !b.disabled) setMode(b.dataset.mode);
  });
  ui.sideTabs.addEventListener('click', e => {
    const b = e.target.closest('button[data-tab]');
    if (b) setSide(true, b.dataset.tab);
  });
  ui.btnNewFile.addEventListener('click', () => startCreate(state.tree.root, 'newFile'));
  ui.btnNewFolder.addEventListener('click', () => startCreate(state.tree.root, 'newFolder'));
  ui.btnOpenFolder.addEventListener('click', () => post({ type: 'cmd', name: 'openFolder' }));

  document.addEventListener('keydown', e => {
    if (e.key === 'Escape') {
      if (!ui.dialogLayer.hidden) { closeDialog(); e.preventDefault(); }
      else if (openMenus.length) { closeMenus(); restoreFocus(); e.preventDefault(); }
    } else if (e.altKey && !e.ctrlKey && (e.key === 'z' || e.key === 'Z') && !state.editor) {
      toggleSetting('wrap');
    }
  });

  // ---- Host messages -----------------------------------------------------------------------

  function onCommand(name, req) {
    switch (name) {
      case 'save': save(false, req); break;
      case 'saveAs': save(true, req); break;
      case 'print': print(); break;
      case 'toggleEdit': toggleEdit(); break;
      case 'edit': setMode(settings.lastEdit || 'split'); break;
      case 'toggleFiles': toggleSideTab('files'); break;
      case 'toggleOutline': toggleSideTab('outline'); break;
      case 'shortcuts': showShortcuts(); break;
    }
  }

  host.addEventListener('message', e => {
    const msg = e.data;
    switch (msg.type) {
      case 'init':
        state.version = msg.version;
        if (msg.accent) document.documentElement.style.setProperty('--sys-accent', msg.accent);
        Object.assign(settings, DEFAULTS, msg.settings && typeof msg.settings === 'object' ? msg.settings : {});
        applyLayoutSettings();
        setSide(settings.side);
        break;
      case 'accent':
        if (msg.value) document.documentElement.style.setProperty('--sys-accent', msg.value);
        break;
      case 'recent':
        state.recent = msg.items;
        if (!state.hasDoc) renderStart();
        break;
      case 'empty': showStart(); break;
      case 'drafts':
        state.drafts = msg.items;
        if (!state.hasDoc) renderStart();
        break;
      case 'recovered': onRecovered(msg); break;
      case 'doc': onDoc(msg); break;
      case 'ping': post({ type: 'pong' }); break;
      case 'render': onRender(msg); break;
      case 'saved': onSaved(msg); break;
      case 'command': onCommand(msg.name, msg.req); break;

      case 'conflict':
        showBanner(`"${state.doc?.name}" was changed by another program.`, [
          { label: 'Reload', run: () => post({ type: 'cmd', name: 'reload' }) },
          { label: 'Keep my version', primary: true, run: () => { } },
        ]);
        break;
      case 'deleted':
        state.forcedDirty = true;
        updateDirty();
        showBanner(`"${state.doc?.name}" was deleted. It stays open here until you close it.`, [
          { label: 'Save it again', primary: true, run: () => save(false) },
        ]);
        break;
      case 'moved':
        setDocInfo({ ...state.doc, path: msg.path, name: msg.name, dir: msg.dir });
        markTreeCurrent();
        break;
      case 'error':
        toast(`Could not open ${msg.name}: ${msg.message}`, { error: true });
        if (!state.hasDoc) showStart();
        break;
      case 'toast': toast(msg.text, { error: msg.error }); break;
      case 'exported':
        toast(`Exported to ${msg.name}` + (msg.note ? ' ' + msg.note : ''), { action: { label: 'Open', run: () => post({ type: 'cmd', name: 'openExport', path: msg.path }) } });
        break;
      case 'insert':
        if (state.editor && state.mode !== 'read' && msg.doc === state.docId) state.editor.insert(msg.text);
        break;
      case 'replaceLines':
        if (!state.editor || !tableSent || msg.doc !== state.docId) break;
        if (!state.editor.replaceLines(msg.from, msg.to, msg.text, tableSent.lines)) toast('The table changed before it could be formatted. Try again.');
        tableSent = null;
        break;
      case 'folder':
        settings.root = msg.path;
        saveSettings();
        state.tree.root = null;
        state.tree.forced = msg.path;
        setSide(true, 'files');
        if (!state.hasDoc) setupTree();
        break;
      case 'list': onList(msg); break;
      case 'fsDone': onFsDone(msg); break;
      case 'focus': refreshTree(); break;
      case 'revealed': break;
    }
  });

  if (window.hljs) hljs.configure({ ignoreUnescapedHTML: true });
  post({ type: 'ready' });
})();
