import { EditorView } from "@codemirror/view";

/** A document of `lines` lines of JavaScript, the same every time. */
export function makeDoc(lines: number): string;

/** The editor on the page that is typed into. */
export function mainView(): EditorView;

/** The read-only editor. */
export function readOnlyView(): EditorView;
