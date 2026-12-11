/** A pasted line whose code matches the expected line but whose indentation does not. */
export interface IndentMismatch {
  /** 0-based line within the change. */
  line: number;
  expectedWidth: number;
  actualWidth: number;
  expectedLine: string;
  actualLine: string;
}

function indentWidth(line: string): number {
  let width = 0;
  for (const ch of line) {
    if (ch === ' ') width += 1;
    else if (ch === '\t') width += 4;
    else break;
  }
  return width;
}

function lines(text: string): string[] {
  const result = (text ?? '').split(/\r?\n|\r/).map((l) => l.trimEnd());
  while (result.length > 0 && result[result.length - 1] === '') result.pop();
  while (result.length > 0 && result[0] === '') result.shift();
  return result;
}

/**
 * The first line of `actual` whose code equals the expected line but whose leading whitespace is wider or narrower.
 * Null when every line matches, or when the code itself differs (the user edited it: that is their change, not a lost
 * indent). Line endings and trailing spaces are ignored; a tab counts as 4 columns, as the aligner counts it.
 */
export function findIndentMismatch(actual: string, expected: string): IndentMismatch | null {
  const a = lines(actual);
  const e = lines(expected);
  if (a.length !== e.length) return null;
  for (let i = 0; i < e.length; i++) {
    if (a[i].trimStart() !== e[i].trimStart()) return null;
  }
  for (let i = 0; i < e.length; i++) {
    const expectedWidth = indentWidth(e[i]);
    const actualWidth = indentWidth(a[i]);
    if (expectedWidth !== actualWidth) {
      return { line: i, expectedWidth, actualWidth, expectedLine: e[i], actualLine: a[i] };
    }
  }
  return null;
}

/** The number of non-blank-edged lines the check compares; the saved document is read over this many lines. */
export function comparedLineCount(expected: string): number {
  return lines(expected).length;
}

/** The leading blank lines `lines` skips, so the saved document is read from the first compared line. */
export function leadingBlankLines(expected: string): number {
  const all = (expected ?? '').split(/\r?\n|\r/);
  let n = 0;
  while (n < all.length && all[n].trim() === '') n++;
  return n;
}

/** One pasted line to re-indent: its index among the pasted text's lines, and the indentation the change gives it. */
export interface IndentRepair {
  pastedLine: number;
  expectedIndent: string;
  actualIndentLength: number;
}

/**
 * The lines of `pasted` to re-indent so they match `expected`: empty when the indentation already matches, null when
 * the code itself differs (the user's edit is never touched) or the line counts differ.
 */
export function indentRepairs(pasted: string, expected: string): IndentRepair[] | null {
  const a = lines(pasted);
  const e = lines(expected);
  if (a.length !== e.length || a.some((l, i) => l.trimStart() !== e[i].trimStart())) return null;
  const raw = (pasted ?? '').split(/\r?\n|\r/);
  const first = leadingBlankLines(pasted);
  const repairs: IndentRepair[] = [];
  for (let i = 0; i < e.length; i++) {
    const expectedIndent = e[i].slice(0, e[i].length - e[i].trimStart().length);
    const actual = raw[first + i];
    const actualIndentLength = actual.length - actual.trimStart().length;
    if (indentWidth(expectedIndent) !== indentWidth(actual)) {
      repairs.push({ pastedLine: first + i, expectedIndent, actualIndentLength });
    }
  }
  return repairs;
}

/**
 * What a paste over the armed change inserts: the armed text when the clipboard holds the same code with other
 * whitespace (on Wayland the editor's own copy can fail, and the app's unindented copy is what the clipboard holds),
 * undefined to paste the clipboard as it is (it is the armed text already, or something else the user chose).
 */
export function armedPasteText(clipboard: string | undefined, armed: string): string | undefined {
  if (!clipboard || !armed.trim()) return undefined;
  const norm = (s: string) => s.replace(/\r\n?/g, '\n');
  if (norm(clipboard) === norm(armed)) return undefined;
  const strip = (s: string) => s.replace(/\s+/g, '');
  return strip(clipboard) === strip(armed) ? armed : undefined;
}
