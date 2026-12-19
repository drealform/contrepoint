import * as vscode from 'vscode';
import { armedPasteText } from '../core/indentationCheck';
import { arePathsEqual } from '../utils/pathUtils';

/** A range as the protocol sends it (0-based lines, UTF-16 columns, which VS Code uses too). */
export interface WireRange {
  start: { line: number; character: number };
  end: { line: number; character: number };
}

export interface ArmedState {
  filePath: string;
  /** The code the change replaces, kept in step with edits above it; null: anywhere in the file. */
  range: vscode.Range | null;
  expectedText: string;
}

/** The armed change from `editor/setArmedChange` params; null (or anything unreadable, a malformed range included) clears it. */
export function readArmedChange(params: any): ArmedState | null {
  if (!params || typeof params !== 'object' || typeof params.filePath !== 'string' || params.filePath.length === 0) return null;
  if (typeof params.expectedText !== 'string') return null;
  if (params.range && !isWireRange(params.range)) return null;
  return { filePath: params.filePath, range: params.range ? toRange(params.range) : null, expectedText: params.expectedText };
}

function isWirePosition(p: any): boolean {
  return !!p && Number.isInteger(p.line) && Number.isInteger(p.character) && p.line >= 0 && p.character >= 0;
}

/** True for a range of the protocol's shape: whole, non-negative line and character numbers. */
export function isWireRange(range: any): range is WireRange {
  return !!range && typeof range === 'object' && isWirePosition(range.start) && isWirePosition(range.end);
}

export function toRange(range: WireRange): vscode.Range {
  return new vscode.Range(range.start.line, range.start.character, range.end.line, range.end.character);
}

/** True when the ranges overlap or meet (a paste at the caret right at the edge counts). */
export function touches(a: vscode.Range, b: vscode.Range): boolean {
  return !a.end.isBefore(b.start) && !b.end.isBefore(a.start);
}

/**
 * A line of the text before a change, in the text after it: lines above the change stay, lines below move by the lines
 * it added or removed, and a line the change replaced goes to the change's first line (the range's start) or last line
 * (its end).
 */
function lineAfter(line: number, change: { range: vscode.Range; text: string }, side: 'start' | 'end'): number {
  const added = change.text.split('\n').length - 1;
  if (line < change.range.start.line) return line;
  if (line > change.range.end.line) return line + added - (change.range.end.line - change.range.start.line);
  return side === 'start' ? change.range.start.line : change.range.start.line + added;
}

/**
 * The range moved by edits above it and grown or shrunk by edits inside it (line counts only). The changes of one VS Code
 * event all name ranges in the text before it, so they are taken from the bottom of the document up: each then still
 * finds the range where its own range says.
 */
export function shiftRange(range: vscode.Range, changes: readonly { range: vscode.Range; text: string }[]): vscode.Range {
  const bottomUp = [...changes].sort((a, b) => b.range.start.line - a.range.start.line || b.range.start.character - a.range.start.character);
  let start = range.start.line;
  let end = range.end.line;
  for (const c of bottomUp) {
    start = lineAfter(start, c, 'start');
    end = lineAfter(end, c, 'end');
  }
  if (start === range.start.line && end === range.end.line) return range;
  return new vscode.Range(start, range.start.character, Math.max(start, end), range.end.character);
}

/**
 * The app's armed change (capability `armedChange`), for VS Code's paste: a paste over it inserts the armed text when
 * the clipboard holds the same code with other whitespace (on Wayland the editor's own copy can fail, and the clipboard
 * then holds the app's copy, not yet indented for its place). One paste, one undo step; any other clipboard text pastes
 * as it is. Everything else about the change (whether it was pasted, its indentation, the save) is the app's.
 */
export class ArmedChange implements vscode.Disposable {
  private armed: ArmedState | null = null;
  private readonly disposables: vscode.Disposable[] = [];

  public get state(): ArmedState | null {
    return this.armed;
  }

  public set(params: any): void {
    this.armed = readArmedChange(params);
  }

  public register(): void {
    this.disposables.push(vscode.workspace.onDidChangeTextDocument((e) => {
      const armed = this.armed;
      if (!armed?.range || e.contentChanges.length === 0 || !this.isArmedFile(e.document)) return;
      armed.range = shiftRange(armed.range, e.contentChanges);
    }));

    const languages = vscode.languages as Partial<typeof vscode.languages> | undefined;
    if (!languages || typeof languages.registerDocumentPasteEditProvider !== 'function' || !vscode.DocumentDropOrPasteEditKind) return;
    const kind = vscode.DocumentDropOrPasteEditKind.Text.append('contrepoint', 'armedChange');
    this.disposables.push(languages.registerDocumentPasteEditProvider({ scheme: 'file' }, {
      provideDocumentPasteEdits: async (document, ranges, dataTransfer) => {
        const text = this.pasteText(document, ranges, await dataTransfer.get('text/plain')?.asString());
        return text === undefined ? undefined : [new vscode.DocumentPasteEdit(text, 'Contrepoint: the armed change', kind)];
      }
    }, { providedPasteEditKinds: [kind], pasteMimeTypes: ['text/plain'] }));
  }

  /** What a paste of `clipboard` into `document` at `ranges` inserts instead, or undefined to paste it as it is. */
  public pasteText(document: vscode.TextDocument, ranges: readonly vscode.Range[], clipboard: string | undefined): string | undefined {
    const armed = this.armed;
    if (!armed || !this.isArmedFile(document) || ranges.length !== 1) return undefined;
    if (armed.range && !touches(ranges[0], armed.range)) return undefined;
    return armedPasteText(clipboard, armed.expectedText);
  }

  public dispose(): void {
    for (const d of this.disposables.splice(0)) d.dispose();
  }

  /** The armed file's own document; a diff side or git ref of it shares its path but is another document. */
  private isArmedFile(document: vscode.TextDocument): boolean {
    return document.uri.scheme === 'file' && this.armed !== null && arePathsEqual(document.uri.fsPath, this.armed.filePath);
  }
}
