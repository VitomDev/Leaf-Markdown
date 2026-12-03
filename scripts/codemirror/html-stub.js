// Leaf doesn't highlight or complete HTML inside Markdown, so @codemirror/lang-html (and the CSS and
// JavaScript languages it pulls in) is replaced by this stub to keep the bundle small.
export function html() { return { support: [], language: { parser: undefined } }; }
export function htmlCompletionSource() { return null; }
