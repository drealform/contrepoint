import { TextSnapshot } from '../core/text';
import * as vscode from 'vscode';

/** The document as the core reads it. */
export function snapshotOf(document: vscode.TextDocument): TextSnapshot {
  return new TextSnapshot({
    text: document.getText(),
    fileName: document.fileName,
    languageId: document.languageId,
    version: document.version,
    eol: document.eol === vscode.EndOfLine.CRLF ? '\r\n' : '\n'
  });
}

export class MockTextLine {
  constructor(public readonly lineNumber: number, public readonly text: string) {}

  get range(): vscode.Range {
    return new vscode.Range(this.lineNumber, 0, this.lineNumber, this.text.length);
  }

  get rangeIncludingLineBreak(): vscode.Range {
    return this.range;
  }

  get firstNonWhitespaceCharacterIndex(): number {
    const match = this.text.match(/\S/);
    return match ? match.index! : 0;
  }

  get isEmptyOrWhitespace(): boolean {
    return this.text.trim().length === 0;
  }
}

export function createMockDocument(
  content: string,
  uriPath: string = '/test.ts',
  languageId: string = 'typescript'
): vscode.TextDocument {
  const normalized = content.replace(/\r\n/g, '\n');
  const lines = normalized.split('\n');

  return {
    uri: vscode.Uri.file(uriPath),
    fileName: uriPath,
    isUntitled: false,
    languageId,
    version: 1,
    isDirty: false,
    isClosed: false,
    save: async () => true,
    eol: vscode.EndOfLine.LF,
    lineCount: lines.length,
    lineAt(lineOrPos: number | vscode.Position): any {
      const lineNum = typeof lineOrPos === 'number' ? lineOrPos : lineOrPos.line;
      if (lineNum < 0 || lineNum >= lines.length) {
        throw new Error(`Line index ${lineNum} out of bounds.`);
      }
      return new MockTextLine(lineNum, lines[lineNum]);
    },
    offsetAt: (pos: vscode.Position) =>
      lines.slice(0, pos.line).reduce((sum, l) => sum + l.length + 1, 0) + pos.character,
    positionAt: (offset: number) => {
      const before = normalized.slice(0, offset);
      const line = before.split('\n').length - 1;
      return new vscode.Position(line, offset - (before.lastIndexOf('\n') + 1));
    },
    getText: (range?: vscode.Range) => {
      if (!range) return normalized;
      const sliceLines = lines.slice(range.start.line, range.end.line + 1);
      if (sliceLines.length === 0) return '';
      const last = sliceLines.length - 1;
      sliceLines[last] = sliceLines[last].slice(0, range.end.character);
      sliceLines[0] = sliceLines[0].slice(range.start.character);
      return sliceLines.join('\n');
    },
    getWordRangeAtPosition: () => undefined,
    validateRange: (range: vscode.Range) => range,
    validatePosition: (pos: vscode.Position) => pos
  } as unknown as vscode.TextDocument;
}
/** The core's snapshot of a mock document, for tests of editor-neutral code. */
export function createMockSnapshot(content: string, uriPath: string = '/test.ts', languageId: string = 'typescript'): TextSnapshot {
  return snapshotOf(createMockDocument(content, uriPath, languageId));
}
