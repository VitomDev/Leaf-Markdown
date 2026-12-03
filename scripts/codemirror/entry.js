// Everything Leaf's editor (src/LeafMarkdown/Web/editor.js) uses from CodeMirror, exposed as window.CM.
export { EditorState, EditorSelection, Compartment, Prec, Transaction, Annotation } from '@codemirror/state';
export {
  EditorView, keymap, drawSelection, dropCursor, highlightActiveLine, highlightActiveLineGutter,
  highlightSpecialChars, lineNumbers, rectangularSelection, crosshairCursor, placeholder, Decoration, ViewPlugin,
} from '@codemirror/view';
export { defaultKeymap, history, historyKeymap, indentMore, indentLess, undo, redo } from '@codemirror/commands';
export {
  syntaxHighlighting, HighlightStyle, indentOnInput, indentUnit, syntaxTree,
} from '@codemirror/language';
export { markdown, markdownLanguage, insertNewlineContinueMarkup, deleteMarkupBackward } from '@codemirror/lang-markdown';
export { search, searchKeymap, highlightSelectionMatches, openSearchPanel, gotoLine } from '@codemirror/search';
export { closeBrackets, closeBracketsKeymap } from '@codemirror/autocomplete';
export { tags } from '@lezer/highlight';
