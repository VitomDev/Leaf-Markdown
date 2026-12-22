// Leaf's Markdown editor, built on CodeMirror 6 (window.CM, from codemirror.min.js).
// Loaded only the first time the user edits, so reading never pays for it.
(() => {
  'use strict';
  const {
    EditorState, EditorSelection, Compartment, Prec, Annotation,
    EditorView, keymap, drawSelection, dropCursor, highlightActiveLine, highlightActiveLineGutter,
    highlightSpecialChars, lineNumbers, rectangularSelection, crosshairCursor, placeholder, Decoration, ViewPlugin,
    defaultKeymap, history, historyKeymap, indentMore, indentLess,
    syntaxHighlighting, HighlightStyle, indentOnInput, indentUnit, syntaxTree,
    markdown, markdownLanguage, insertNewlineContinueMarkup, deleteMarkupBackward,
    search, searchKeymap, highlightSelectionMatches, openSearchPanel, gotoLine,
    closeBrackets, closeBracketsKeymap, tags: t,
  } = window.CM;

  // ---- Look -------------------------------------------------------------------------------

  const highlight = HighlightStyle.define([
    { tag: t.heading1, fontWeight: '700', fontSize: '1.3em', color: 'var(--cm-heading)' },
    { tag: t.heading2, fontWeight: '700', fontSize: '1.18em', color: 'var(--cm-heading)' },
    { tag: t.heading3, fontWeight: '700', fontSize: '1.08em', color: 'var(--cm-heading)' },
    { tag: [t.heading4, t.heading5, t.heading6], fontWeight: '700', color: 'var(--cm-heading)' },
    { tag: t.strong, fontWeight: '700' },
    { tag: t.emphasis, fontStyle: 'italic' },
    { tag: t.strikethrough, textDecoration: 'line-through' },
    { tag: t.link, color: 'var(--cm-link)' },
    { tag: [t.url, t.labelName], color: 'var(--cm-url)' },
    { tag: t.string, color: 'var(--cm-string)' },
    { tag: t.monospace, color: 'var(--cm-code)' },
    { tag: t.quote, color: 'var(--fg-2)' },
    { tag: [t.processingInstruction, t.contentSeparator, t.escape], color: 'var(--cm-mark)' },
    { tag: t.atom, color: 'var(--accent)' },
    { tag: t.comment, color: 'var(--fg-3)', fontStyle: 'italic' },
    { tag: t.meta, color: 'var(--fg-3)' },
    { tag: [t.angleBracket, t.tagName, t.attributeName], color: 'var(--cm-mark)' },
  ]);

  const theme = EditorView.theme({
    '&': { height: '100%', fontSize: 'var(--cm-size, 14px)', backgroundColor: 'var(--bg)', color: 'var(--cm-fg)' },
    '.cm-scroller': { fontFamily: 'var(--mono)', lineHeight: '1.65', overflow: 'auto' },
    '.cm-content': { padding: '20px 0 45vh', caretColor: 'var(--fg)' },
    '.cm-line': { padding: '0 28px' },
    '&.cm-focused .cm-cursor': { borderLeftColor: 'var(--fg)', borderLeftWidth: '2px' },
    '.cm-selectionBackground': { backgroundColor: 'color-mix(in srgb, var(--fg) 13%, transparent) !important' },
    '&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground': { backgroundColor: 'var(--sel) !important' },
    '.cm-activeLine': { backgroundColor: 'color-mix(in srgb, var(--fg) 3.5%, transparent)' },
    '.cm-gutters': { backgroundColor: 'var(--bg)', color: 'var(--fg-3)', border: 'none' },
    '.cm-lineNumbers .cm-gutterElement': { padding: '0 4px 0 14px', minWidth: '28px' },
    '.cm-activeLineGutter': { backgroundColor: 'transparent', color: 'var(--fg)' },
    '.cm-searchMatch': { backgroundColor: 'color-mix(in srgb, #f2cc60 45%, transparent)', borderRadius: '2px' },
    '.cm-searchMatch.cm-searchMatch-selected': { backgroundColor: 'color-mix(in srgb, #ff9632 70%, transparent)' },
    '.cm-selectionMatch': { backgroundColor: 'color-mix(in srgb, var(--accent) 16%, transparent)' },
    '.cm-matchingBracket, &.cm-focused .cm-matchingBracket': { backgroundColor: 'transparent', outline: '1px solid var(--fg-3)' },
    '.cm-placeholder': { color: 'var(--fg-3)' },
    '.cm-panels': { backgroundColor: 'var(--bg-2)', color: 'var(--fg)', fontFamily: 'var(--ui-font)', fontSize: '13px' },
    '.cm-panels.cm-panels-top': { borderBottom: '1px solid var(--border-2)' },
    '.cm-panels.cm-panels-bottom': { borderTop: '1px solid var(--border-2)' },
    '.cm-panel.cm-search': { padding: '6px 34px 6px 10px' },
    '.cm-panel.cm-search label': { fontSize: '12px', color: 'var(--fg-2)', marginRight: '8px' },
    '.cm-panel.cm-search [name=close]': { fontSize: '18px', color: 'var(--fg-2)', right: '8px', top: '4px' },
    '.cm-textfield': {
      font: 'inherit', fontSize: '13px', height: '26px', padding: '0 8px', margin: '2px 4px 2px 0', color: 'var(--fg)',
      backgroundColor: 'var(--bg)', border: '1px solid var(--border)', borderRadius: '5px', outline: 'none',
    },
    '.cm-textfield:focus': { borderColor: 'var(--accent)' },
    '.cm-button': {
      font: 'inherit', fontSize: '12px', height: '26px', padding: '0 10px', margin: '2px 4px 2px 0', color: 'var(--fg)',
      backgroundImage: 'none', backgroundColor: 'var(--bg)', border: '1px solid var(--border)', borderRadius: '5px',
    },
    '.cm-button:hover': { backgroundColor: 'var(--bg-hover)' },
    '.cm-panel.cm-gotoLine': { padding: '6px 10px' },
    '.cm-panel.cm-gotoLine label': { fontSize: '13px' },
  });

  // Lines of prose read better at a comfortable width when the editor has the whole window.
  const editOnlyWidth = EditorView.theme({ '.mode-edit & .cm-content': { maxWidth: '920px', margin: '0 auto' } });

  // Quotes aren't paired: apostrophes in prose ("don't") would get in the way.
  const bracketPairs = markdownLanguage.data.of({ closeBrackets: { brackets: ['(', '[', '{', '`', '"'] } });

  const External = Annotation.define();

  // YAML front matter (--- ... --- at the very top) is metadata, not a heading and a rule.
  const FrontMatter = {
    defineNodes: [{ name: 'FrontMatter', block: true, style: t.meta }],
    parseBlock: [{
      name: 'FrontMatter',
      before: 'HorizontalRule',
      parse(cx, line) {
        if (cx.lineStart !== 0 || !/^---[ \t]*$/.test(line.text)) return false;
        while (cx.nextLine()) {
          if (/^(---|\.\.\.)[ \t]*$/.test(line.text)) { cx.nextLine(); break; }
        }
        cx.addElement(cx.elt('FrontMatter', 0, cx.prevLineEnd()));
        return true;
      },
    }],
  };

  // ---- Spell check -------------------------------------------------------------------------

  // The browser's spell checker (Windows' own, in the user's languages) is for the prose only:
  // code, URLs, link references, HTML, emoji codes and front matter are marked spellcheck=false.
  const noSpellNodes = new Set([
    'InlineCode', 'FencedCode', 'CodeBlock', 'URL', 'Autolink', 'LinkLabel', 'HTMLBlock', 'HTMLTag',
    'Comment', 'CommentBlock', 'ProcessingInstruction', 'ProcessingInstructionBlock', 'Emoji', 'FrontMatter',
  ]);
  const noSpellMark = Decoration.mark({ attributes: { spellcheck: 'false' } });

  function noSpellRanges(view) {
    const ranges = [];
    const tree = syntaxTree(view.state);
    for (const { from, to } of view.visibleRanges) {
      tree.iterate({
        from, to,
        enter(node) {
          if (!noSpellNodes.has(node.name)) return undefined;
          if (node.to > node.from) ranges.push(noSpellMark.range(node.from, node.to));
          return false;
        },
      });
    }
    return Decoration.set(ranges, true);
  }

  const noSpell = ViewPlugin.fromClass(class {
    constructor(view) { this.decorations = noSpellRanges(view); }
    update(u) {
      if (u.docChanged || u.viewportChanged || syntaxTree(u.startState) !== syntaxTree(u.state)) this.decorations = noSpellRanges(u.view);
    }
  }, { decorations: v => v.decorations });

  const spellExtensions = on => on ? [EditorView.contentAttributes.of({ spellcheck: 'true' }), noSpell] : EditorView.contentAttributes.of({ spellcheck: 'false' });

  // ---- Links -------------------------------------------------------------------------------

  // Pasting a URL over selected text makes a link of it: "[text](url)".
  function linkOverSelection(view, url) {
    const { state } = view;
    const ranges = state.selection.ranges;
    if (ranges.some(r => r.empty)) return false;
    const plain = r => {
      const text = state.sliceDoc(r.from, r.to);
      return !text.includes('\n') && !/^\s*(?:[a-z][a-z0-9+.-]*:|www\.)/i.test(text) && !/^\s*!?\[.*\]\(.*\)\s*$/.test(text);
    };
    if (!ranges.every(plain)) return false;
    view.dispatch(state.changeByRange(r => {
      const insert = '[' + state.sliceDoc(r.from, r.to) + '](' + url + ')';
      return { changes: { from: r.from, to: r.to, insert }, range: EditorSelection.cursor(r.from + insert.length) };
    }), { userEvent: 'input.paste', scrollIntoView: true });
    return true;
  }

  // ---- Inline formatting ------------------------------------------------------------------

  // Wraps each selection (or the word at the cursor) in mark, or unwraps it if it's already wrapped.
  function toggleInline(view, mark, alternatives = []) {
    const { state } = view;
    const marks = [mark, ...alternatives];
    const tr = state.changeByRange(range => {
      let { from, to } = range;
      if (from === to) {
        const word = state.wordAt(from);
        if (word) ({ from, to } = word);
      }
      for (const m of marks) {
        const len = m.length;
        const before = state.sliceDoc(from - len, from);
        const after = state.sliceDoc(to, to + len);
        // A single * next to ** is part of bold, not italic.
        const partOfBold = m === '*' && (state.sliceDoc(from - 2, from) === '**') !== (state.sliceDoc(from - 3, from) === '***');
        if (before === m && after === m && !partOfBold) {
          return {
            changes: [{ from: from - len, to: from }, { from: to, to: to + len }],
            range: range.empty ? EditorSelection.cursor(range.head - len) : EditorSelection.range(from - len, to - len),
          };
        }
        const text = state.sliceDoc(from, to);
        if (text.length >= 2 * len && text.startsWith(m) && text.endsWith(m) && !(m === '*' && text.startsWith('**'))) {
          return { changes: { from, to, insert: text.slice(len, -len) }, range: EditorSelection.range(from, to - 2 * len) };
        }
      }
      if (from === to) return { changes: { from, insert: mark + mark }, range: EditorSelection.cursor(from + mark.length) };
      return {
        changes: [{ from, insert: mark }, { from: to, insert: mark }],
        range: range.empty ? EditorSelection.cursor(range.head + mark.length) : EditorSelection.range(from + mark.length, to + mark.length),
      };
    });
    view.dispatch(state.update(tr, { scrollIntoView: true, userEvent: 'input.format' }));
    return true;
  }

  function insertLink(view) {
    const { state } = view;
    const tr = state.changeByRange(range => {
      const text = state.sliceDoc(range.from, range.to);
      if (/^(https?:\/\/|mailto:|www\.)\S+$/i.test(text)) {
        const insert = `[](${text})`;
        return { changes: { from: range.from, to: range.to, insert }, range: EditorSelection.cursor(range.from + 1) };
      }
      const url = 'https://';
      const insert = `[${text}](${url})`;
      const urlFrom = range.from + text.length + 3;
      return {
        changes: { from: range.from, to: range.to, insert },
        range: text ? EditorSelection.range(urlFrom, urlFrom + url.length) : EditorSelection.cursor(range.from + 1),
      };
    });
    view.dispatch(state.update(tr, { scrollIntoView: true, userEvent: 'input.format' }));
    return true;
  }

  // ---- Line formatting --------------------------------------------------------------------

  function selectedLines(state) {
    const seen = new Set();
    const lines = [];
    for (const r of state.selection.ranges) {
      const end = r.to > r.from && state.doc.lineAt(r.to).from === r.to ? r.to - 1 : r.to;
      for (let n = state.doc.lineAt(r.from).number; n <= state.doc.lineAt(end).number; n++) {
        if (!seen.has(n)) { seen.add(n); lines.push(state.doc.line(n)); }
      }
    }
    return lines.sort((a, b) => a.number - b.number);
  }

  function setHeading(view, level) {
    const { state } = view;
    const lines = selectedLines(state);
    const current = lines.map(l => (/^ {0,3}(#{1,6})(?:\s|$)/.exec(l.text) || [, ''])[1].length);
    const off = current.every(c => c === level);
    const changes = lines.map(line => {
      const m = /^( {0,3})(#{1,6}(?:[ \t]+|$))?/.exec(line.text);
      const from = line.from + m[1].length;
      return { from, to: from + (m[2] || '').length, insert: off || level === 0 ? '' : '#'.repeat(level) + ' ' };
    });
    view.dispatch({ changes, scrollIntoView: true, userEvent: 'input.format' });
    return true;
  }

  const LIST = /^(\s*)([-*+]|\d+[.)])([ \t]+)(\[[ xX]\][ \t]+)?/;
  const PREFIX = {
    ul: /^(\s*)[-*+][ \t]+(?!\[[ xX]\])/,
    ol: /^(\s*)\d+[.)][ \t]+/,
    task: /^(\s*)(?:[-*+]|\d+[.)])[ \t]+\[[ xX]\][ \t]+/,
    quote: /^(\s*)>[ \t]?/,
  };

  function toggleLinePrefix(view, kind) {
    const { state } = view;
    const lines = selectedLines(state).filter((l, i, all) => all.length === 1 || l.text.trim());
    const allHave = lines.every(l => PREFIX[kind].test(l.text));
    let n = 1;
    const changes = lines.map(line => {
      if (allHave) {
        const m = PREFIX[kind].exec(line.text);
        return { from: line.from + m[1].length, to: line.from + m[0].length, insert: '' };
      }
      // Replace any other list marker (or task box) on the line, keeping its indentation.
      const existing = kind === 'quote' ? /^(\s*)/.exec(line.text) : LIST.exec(line.text) || /^(\s*)/.exec(line.text);
      const indent = existing[1].length;
      const insert = kind === 'ul' ? '- ' : kind === 'ol' ? `${n++}. ` : kind === 'task' ? '- [ ] ' : '> ';
      return { from: line.from + indent, to: line.from + existing[0].length, insert };
    });
    view.dispatch({ changes, scrollIntoView: true, userEvent: 'input.format' });
    return true;
  }

  function codeBlock(view) {
    const { state } = view;
    const r = state.selection.main;
    const first = state.doc.lineAt(r.from), last = state.doc.lineAt(r.to);
    if (r.empty) {
      const prefix = first.text.trim() ? '\n' : '';
      const insert = prefix + '```\n\n```';
      const at = first.text.trim() ? first.to : first.from;
      view.dispatch({ changes: { from: at, to: first.text.trim() ? at : first.to, insert }, selection: { anchor: at + prefix.length + 3 }, scrollIntoView: true, userEvent: 'input.format' });
    } else {
      view.dispatch({
        changes: [{ from: first.from, insert: '```\n' }, { from: last.to, insert: '\n```' }],
        selection: { anchor: first.from + 3 },
        scrollIntoView: true, userEvent: 'input.format',
      });
    }
    return true;
  }

  function insertBlock(view, text, selectFrom, selectTo) {
    const { state } = view;
    const line = state.doc.lineAt(state.selection.main.head);
    let at = line.text.trim() ? line.to : line.from;
    let prefix = line.text.trim() ? '\n\n' : '';
    if (!line.text.trim() && line.number > 1 && state.doc.line(line.number - 1).text.trim()) prefix = '\n';
    const insert = prefix + text + (line.text.trim() || line.number < state.doc.lines ? '\n' : '');
    const base = at + prefix.length;
    view.dispatch({
      changes: { from: at, to: line.text.trim() ? at : line.to, insert },
      selection: EditorSelection.range(base + selectFrom, base + selectTo),
      scrollIntoView: true, userEvent: 'input.format',
    });
    return true;
  }

  const TABLE = '| Column 1 | Column 2 | Column 3 |\n| -------- | -------- | -------- |\n|          |          |          |';
  const insertTable = view => insertBlock(view, TABLE, 2, 10);
  const insertRule = view => insertBlock(view, '---', 3, 3);

  // ---- Tab: lists, tables, plain text ------------------------------------------------------

  function listInfo(text) {
    const m = LIST.exec(text);
    return m && { indent: m[1].replace(/\t/g, '    ').length, width: m[2].length + m[3].length };
  }

  // The nearest list item above `line` whose indent satisfies test, stopping at a non-indented paragraph.
  function findListAbove(state, line, test) {
    for (let n = line.number - 1, seen = 0; n >= 1 && seen < 500; n--, seen++) {
      const text = state.doc.line(n).text;
      if (!text.trim()) continue;
      const info = listInfo(text);
      if (info && test(info)) return info;
      if (!info && !/^\s/.test(text)) return null;
    }
    return null;
  }

  function shiftLines(view, lines, delta) {
    const changes = [];
    for (const line of lines) {
      if (!line.text.trim() && lines.length > 1) continue;
      if (delta > 0) changes.push({ from: line.from, insert: ' '.repeat(delta) });
      else {
        const lead = /^[ \t]*/.exec(line.text)[0];
        let remove = 0, width = 0;
        while (remove < lead.length && width < -delta) { width += lead[remove] === '\t' ? 4 : 1; remove++; }
        if (remove) changes.push({ from: line.from, to: line.from + remove });
      }
    }
    if (changes.length) view.dispatch({ changes, userEvent: delta > 0 ? 'input.indent' : 'delete.dedent' });
    return true;
  }

  const isTableRow = text => /^\s*\|/.test(text);

  function pipes(text) {
    const out = [];
    let code = false;
    for (let i = 0; i < text.length; i++) {
      if (text[i] === '\\') { i++; continue; }
      if (text[i] === '`') code = !code;
      else if (text[i] === '|' && !code) out.push(i);
    }
    return out;
  }

  // Moves to the next (or previous) table cell, selecting its text. Past the last cell, adds a row.
  function moveCell(view, dir) {
    const { state } = view;
    const sel = state.selection.main;
    const line = state.doc.lineAt(sel.head);
    if (!isTableRow(line.text)) return false;
    const isDelimiter = text => /^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$/.test(text);
    const cellsOf = l => {
      const p = pipes(l.text);
      const cells = [];
      for (let i = 0; i + 1 < p.length; i++) {
        const raw = l.text.slice(p[i] + 1, p[i + 1]);
        const from = l.from + p[i] + 1 + (raw.length - raw.trimStart().length);
        cells.push({ from, to: from + raw.trim().length, start: l.from + p[i] + 1, end: l.from + p[i + 1] });
      }
      return cells;
    };
    const select = c => view.dispatch({ selection: EditorSelection.range(c.from, c.to), scrollIntoView: true });
    const rowAt = (n, step) => {
      while (n >= 1 && n <= state.doc.lines && isDelimiter(state.doc.line(n).text)) n += step;
      return n >= 1 && n <= state.doc.lines && isTableRow(state.doc.line(n).text) ? cellsOf(state.doc.line(n)) : null;
    };

    const cells = cellsOf(line);
    const index = cells.findIndex(c => sel.head >= c.start && sel.head <= c.end);
    if (dir > 0) {
      if (index + 1 < cells.length) { select(cells[index + 1]); return true; }
      const next = rowAt(line.number + 1, 1);
      if (next && next.length) { select(next[0]); return true; }
      const row = '\n|' + '  |'.repeat(Math.max(cells.length, 1));
      view.dispatch({ changes: { from: line.to, insert: row }, selection: { anchor: line.to + 3 }, scrollIntoView: true, userEvent: 'input' });
      return true;
    }
    if (index > 0) { select(cells[index - 1]); return true; }
    const prev = rowAt(line.number - 1, -1);
    if (prev && prev.length) select(prev[prev.length - 1]);
    return true;
  }

  function tab(view) {
    const { state } = view;
    const sel = state.selection.main;
    const multiLine = state.doc.lineAt(sel.from).number !== state.doc.lineAt(sel.to).number;
    const line = state.doc.lineAt(sel.head);
    if (!multiLine && state.selection.ranges.length === 1 && isTableRow(line.text)) return moveCell(view, 1);

    const info = listInfo(line.text);
    if (info) {
      const sibling = findListAbove(state, line, i => i.indent <= info.indent);
      const delta = sibling && sibling.indent === info.indent ? sibling.width : 0;
      if (!delta) return true; // the first item of a list can't be nested
      return shiftLines(view, selectedLines(state), delta);
    }
    if (multiLine) return indentMore(view);
    // Plain text: spaces up to the next multiple of four.
    const col = sel.head - line.from;
    const insert = ' '.repeat(4 - (col % 4));
    view.dispatch(state.replaceSelection(insert), { userEvent: 'input' });
    return true;
  }

  function shiftTab(view) {
    const { state } = view;
    const sel = state.selection.main;
    const line = state.doc.lineAt(sel.head);
    const multiLine = state.doc.lineAt(sel.from).number !== state.doc.lineAt(sel.to).number;
    if (!multiLine && state.selection.ranges.length === 1 && isTableRow(line.text)) return moveCell(view, -1);

    const info = listInfo(line.text);
    if (info) {
      if (info.indent === 0) return true;
      const parent = findListAbove(state, line, i => i.indent < info.indent);
      return shiftLines(view, selectedLines(state), info.indent - (parent ? parent.indent : 0));
    }
    return indentLess(view);
  }

  // ---- Paste and drop ---------------------------------------------------------------------

  function toBase64(buffer) {
    const bytes = new Uint8Array(buffer);
    let binary = '';
    for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
    return btoa(binary);
  }

  function create(parent, opts) {
    const wrap = new Compartment();
    const numbers = new Compartment();
    const spell = new Compartment();
    const post = opts.post;

    const leafKeymap = [
      { key: 'Mod-b', run: v => toggleInline(v, '**', ['__']) },
      { key: 'Mod-i', run: v => toggleInline(v, '*', ['_']) },
      { key: 'Mod-Shift-x', run: v => toggleInline(v, '~~') },
      { key: 'Mod-`', run: v => toggleInline(v, '`') },
      { key: 'Mod-Shift-`', run: codeBlock },
      { key: 'Mod-k', run: insertLink },
      { key: 'Mod-1', run: v => setHeading(v, 1) },
      { key: 'Mod-2', run: v => setHeading(v, 2) },
      { key: 'Mod-3', run: v => setHeading(v, 3) },
      { key: 'Mod-4', run: v => setHeading(v, 4) },
      { key: 'Mod-5', run: v => setHeading(v, 5) },
      { key: 'Mod-6', run: v => setHeading(v, 6) },
      { key: 'Mod-Shift-7', run: v => toggleLinePrefix(v, 'ol') },
      { key: 'Mod-Shift-8', run: v => toggleLinePrefix(v, 'ul') },
      { key: 'Mod-Shift-9', run: v => toggleLinePrefix(v, 'task') },
      { key: 'Mod-Shift-.', run: v => toggleLinePrefix(v, 'quote') },
      { key: 'Alt-Shift-f', run: () => { opts.onFormatTable(); return true; } },
      { key: 'Alt-z', run: () => { opts.onToggleWrap(); return true; } },
      { key: 'Mod-g', run: gotoLine },
      { key: 'Tab', run: tab, shift: shiftTab },
    ];

    let showWrap = opts.wrap, showNumbers = opts.lineNumbers, spellOn = opts.spellcheck !== false;
    const makeState = doc => EditorState.create({
        doc,
        extensions: [
          numbers.of(showNumbers ? [lineNumbers(), highlightActiveLineGutter()] : []),
          highlightSpecialChars(),
          history(),
          drawSelection(),
          dropCursor(),
          EditorState.allowMultipleSelections.of(true),
          indentOnInput(),
          closeBrackets(),
          bracketPairs,
          rectangularSelection(),
          crosshairCursor(),
          highlightActiveLine(),
          highlightSelectionMatches(),
          search({ top: true }),
          markdown({ base: markdownLanguage, addKeymap: false, completeHTMLTags: false, extensions: [FrontMatter] }),
          syntaxHighlighting(highlight),
          indentUnit.of('    '),
          EditorState.tabSize.of(4),
          wrap.of(showWrap ? EditorView.lineWrapping : []),
          placeholder('Start writing Markdown…'),
          spell.of(spellExtensions(spellOn)),
          theme,
          editOnlyWidth,
          Prec.highest(keymap.of(leafKeymap)),
          keymap.of([
            { key: 'Enter', run: insertNewlineContinueMarkup },
            { key: 'Backspace', run: deleteMarkupBackward },
            ...closeBracketsKeymap,
            ...searchKeymap,
            ...historyKeymap,
            ...defaultKeymap,
          ]),
          EditorView.contentAttributes.of({ autocorrect: 'off', autocapitalize: 'off', 'aria-label': 'Markdown source' }),
          EditorView.updateListener.of(u => {
            if (u.docChanged) opts.onChange(u.transactions.some(tr => tr.annotation(External)));
            if (u.selectionSet || u.docChanged) opts.onCursor();
          }),
          EditorView.domEventHandlers({
            paste(event, v) {
              const data = event.clipboardData;
              if (!data) return false;
              const text = data.getData('text/plain') || '';
              if (text.length) {
                const url = text.trim();
                if (!/^(?:https?:\/\/|mailto:)\S+$/i.test(url) || !linkOverSelection(v, url)) return false;
                event.preventDefault();
                return true;
              }
              const item = [...data.items].find(i => i.kind === 'file' && i.type.startsWith('image/'));
              if (!item) return false;
              event.preventDefault();
              const file = item.getAsFile();
              const doc = opts.docId(); // the one it was pasted in, even if another is open by then
              if (file) file.arrayBuffer().then(buf => post({ type: 'pasteImage', doc, mime: file.type, data: toBase64(buf) }));
              return true;
            },
            drop(event, v) {
              const files = event.dataTransfer && event.dataTransfer.files;
              if (!files || !files.length) return false;
              event.preventDefault();
              const pos = v.posAtCoords({ x: event.clientX, y: event.clientY });
              if (pos != null) v.dispatch({ selection: { anchor: pos } });
              window.chrome.webview.postMessageWithAdditionalObjects({ type: 'drop', target: 'editor', doc: opts.docId() }, files);
              return true;
            },
          }),
        ],
      });
    const view = new EditorView({ parent, state: makeState(opts.doc) });

    const api = {
      view,
      getText: () => view.state.doc.toString(),
      get doc() { return view.state.doc; },
      focus: () => view.focus(),

      // Replaces the whole text. A reload of the same file keeps the cursor and scroll position and
      // can't be undone; another file gets a fresh editor state, so undo never reaches the old one.
      setText(text, keepView) {
        if (!keepView) {
          view.setState(makeState(text));
          view.scrollDOM.scrollTop = 0;
          return;
        }
        const sel = view.state.selection.main;
        const top = view.scrollDOM.scrollTop;
        view.dispatch({
          changes: { from: 0, to: view.state.doc.length, insert: text },
          selection: { anchor: Math.min(sel.anchor, text.length), head: Math.min(sel.head, text.length) },
          annotations: [External.of(true), CM.Transaction.addToHistory.of(false)],
        });
        view.scrollDOM.scrollTop = top;
      },

      // Replaces the whole text as an edit the user can undo (restoring recovered changes).
      replaceAll(text) {
        view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: text }, userEvent: 'input.restore' });
      },

      insert(text) {
        view.dispatch(view.state.replaceSelection(text), { scrollIntoView: true, userEvent: 'input.paste' });
        view.focus();
      },

      // Replaces lines from..to (1-based, inclusive), keeping the cursor on the same line. Returns
      // false, changing nothing, if they're no longer the ones in expected.
      replaceLines(from, to, text, expected) {
        const { doc } = view.state;
        if (from < 1 || to > doc.lines || to - from + 1 !== expected.length) return false;
        if (expected.some((line, i) => doc.line(from + i).text !== line)) return false;
        const start = doc.line(from).from, end = doc.line(to).to;
        const head = view.state.selection.main.head;
        const line = doc.lineAt(head);
        view.dispatch({ changes: { from: start, to: end, insert: text }, userEvent: 'input.format' });
        const n = Math.min(line.number, view.state.doc.lines);
        const l = view.state.doc.line(n);
        view.dispatch({ selection: { anchor: Math.min(l.from + (head - line.from), l.to) } });
        return true;
      },

      // The table around the cursor: its first and last line (1-based) and their text.
      tableAtCursor() {
        const { doc } = view.state;
        const at = doc.lineAt(view.state.selection.main.head).number;
        const isRow = n => n >= 1 && n <= doc.lines && doc.line(n).text.includes('|') && doc.line(n).text.trim() !== '';
        if (!isRow(at)) return null;
        let from = at, to = at;
        while (isRow(from - 1)) from--;
        while (isRow(to + 1)) to++;
        const lines = [];
        for (let n = from; n <= to; n++) lines.push(doc.line(n).text);
        return { from, to, lines };
      },

      // Flips the [ ] / [x] box of the task on line n (1-based).
      toggleTask(n) {
        const { doc } = view.state;
        if (n < 1 || n > doc.lines) return;
        const line = doc.line(n);
        const m = /^(\s*(?:>\s*)*(?:[-*+]|\d+[.)])[ \t]+\[)([ xX])\]/.exec(line.text);
        if (!m) return;
        const pos = line.from + m[1].length;
        view.dispatch({ changes: { from: pos, to: pos + 1, insert: m[2] === ' ' ? 'x' : ' ' }, userEvent: 'input.toggle' });
      },

      // Puts line n (1-based) at the top of the editor and the cursor on it.
      goToLine(n, focus = true) {
        const { doc } = view.state;
        const line = doc.line(Math.max(1, Math.min(n, doc.lines)));
        view.dispatch({ selection: { anchor: line.from }, effects: EditorView.scrollIntoView(line.from, { y: 'start', yMargin: 20 }) });
        if (focus) view.focus();
      },

      // The line at the top of the visible area, with a fraction for how far into it the view is.
      // (Heights here are relative to the top of the document, as CodeMirror's line blocks are.)
      topLine() {
        const h = view.scrollDOM.getBoundingClientRect().top - view.documentTop;
        const block = view.lineBlockAtHeight(Math.max(h, 0));
        const line = view.state.doc.lineAt(block.from).number;
        const frac = block.height > 0 ? Math.min(Math.max((h - block.top) / block.height, 0), 0.999) : 0;
        return line + frac;
      },

      // Scrolls so that the given (fractional, 1-based) line is at the top.
      scrollToLine(pos) {
        const { doc } = view.state;
        const n = Math.max(1, Math.min(Math.floor(pos), doc.lines));
        const block = view.lineBlockAt(doc.line(n).from);
        const scroller = view.scrollDOM;
        const docTop = view.documentTop - scroller.getBoundingClientRect().top + scroller.scrollTop;
        scroller.scrollTop = docTop + block.top + block.height * (pos - Math.floor(pos));
      },

      cursorInfo() {
        const { state } = view;
        const r = state.selection.main;
        const line = state.doc.lineAt(r.head);
        let selected = 0;
        for (const range of state.selection.ranges) selected += range.to - range.from;
        return { line: line.number, col: r.head - line.from + 1, selected, cursors: state.selection.ranges.length };
      },

      setWrap(on) {
        showWrap = on;
        view.dispatch({ effects: wrap.reconfigure(on ? EditorView.lineWrapping : []) });
      },
      setLineNumbers(on) {
        showNumbers = on;
        view.dispatch({ effects: numbers.reconfigure(on ? [lineNumbers(), highlightActiveLineGutter()] : []) });
      },
      setSpellcheck(on) {
        spellOn = on;
        view.dispatch({ effects: spell.reconfigure(spellExtensions(on)) });
      },
      openSearch: () => { view.focus(); openSearchPanel(view); },

      // Toolbar and menu commands.
      run(name) {
        const commands = {
          bold: v => toggleInline(v, '**', ['__']),
          italic: v => toggleInline(v, '*', ['_']),
          strike: v => toggleInline(v, '~~'),
          code: v => toggleInline(v, '`'),
          codeBlock,
          link: insertLink,
          h1: v => setHeading(v, 1), h2: v => setHeading(v, 2), h3: v => setHeading(v, 3),
          h4: v => setHeading(v, 4), h5: v => setHeading(v, 5), h6: v => setHeading(v, 6), paragraph: v => setHeading(v, 0),
          ul: v => toggleLinePrefix(v, 'ul'), ol: v => toggleLinePrefix(v, 'ol'),
          task: v => toggleLinePrefix(v, 'task'), quote: v => toggleLinePrefix(v, 'quote'),
          table: insertTable, rule: insertRule,
          undo: v => CM.undo(v), redo: v => CM.redo(v),
        };
        const fn = commands[name];
        if (fn) { fn(view); view.focus(); }
      },
    };
    return api;
  }

  window.LeafEditor = { create };
})();
