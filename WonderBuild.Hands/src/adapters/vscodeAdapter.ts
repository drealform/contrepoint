import * as vscode from 'vscode';
import { Position, Range, TextSnapshot } from '../core/text';

/**
 * The only bridge between VS Code's document types and the editor-neutral core. The core reads TextSnapshots and
 * returns its own Positions and Ranges; anything handed back to a VS Code API goes through toVsRange/toVsPosition,
 * because VS Code rejects positions and ranges it did not create.
 */

export function snapshotOf(document: vscode.TextDocument): TextSnapshot {
  return new TextSnapshot({
    text: document.getText(),
    fileName: document.fileName,
    languageId: document.languageId,
    version: document.version,
    eol: document.eol === vscode.EndOfLine.CRLF ? '\r\n' : '\n'
  });
}

export function toVsPosition(position: Position): vscode.Position {
  return new vscode.Position(position.line, position.character);
}

export function toVsRange(range: Range): vscode.Range {
  return new vscode.Range(range.start.line, range.start.character, range.end.line, range.end.character);
}

export function toVsRangeOrUndefined(range: Range | undefined): vscode.Range | undefined {
  return range ? toVsRange(range) : undefined;
}
