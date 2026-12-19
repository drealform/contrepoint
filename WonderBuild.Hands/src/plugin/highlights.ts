import * as vscode from 'vscode';
import { arePathsEqual } from '../utils/pathUtils';

export type HighlightKind = 'change' | 'delete';

/**
 * The armed change's highlight (`editor/setHighlight`): one at a time, in every editor that shows its file, also one
 * opened later. A change's code is shaded as a selection highlight; code to delete as removed lines.
 */
export class Highlights implements vscode.Disposable {
  private changeType: vscode.TextEditorDecorationType | undefined;
  private deleteType: vscode.TextEditorDecorationType | undefined;
  private current: { filePath: string; range: vscode.Range; kind: HighlightKind } | null = null;
  private readonly subscription: vscode.Disposable;

  constructor() {
    this.subscription = vscode.window.onDidChangeVisibleTextEditors(() => this.apply());
  }

  public set(filePath: string, range: vscode.Range | null, kind: HighlightKind): void {
    this.current = range ? { filePath, range, kind } : null;
    this.apply();
  }

  public clear(): void {
    this.current = null;
    this.apply();
  }

  public dispose(): void {
    this.subscription.dispose();
    this.changeType?.dispose();
    this.deleteType?.dispose();
  }

  private apply(): void {
    const change = this.change();
    const remove = this.remove();
    const current = this.current;
    for (const editor of vscode.window.visibleTextEditors) {
      const shown = current !== null && editor.document.uri.scheme === 'file' && arePathsEqual(editor.document.uri.fsPath, current.filePath);
      editor.setDecorations(change, shown && current!.kind === 'change' ? [current!.range] : []);
      editor.setDecorations(remove, shown && current!.kind === 'delete' ? [current!.range] : []);
    }
  }

  private change(): vscode.TextEditorDecorationType {
    this.changeType ??= vscode.window.createTextEditorDecorationType({
      backgroundColor: new vscode.ThemeColor('editor.selectionHighlightBackground'),
      isWholeLine: false,
      overviewRulerColor: new vscode.ThemeColor('editorOverviewRuler.rangeHighlightForeground'),
      overviewRulerLane: vscode.OverviewRulerLane.Right
    });
    return this.changeType;
  }

  private remove(): vscode.TextEditorDecorationType {
    this.deleteType ??= vscode.window.createTextEditorDecorationType({
      backgroundColor: new vscode.ThemeColor('diffEditor.removedTextBackground'),
      isWholeLine: true,
      overviewRulerColor: new vscode.ThemeColor('editorOverviewRuler.errorForeground'),
      overviewRulerLane: vscode.OverviewRulerLane.Right
    });
    return this.deleteType;
  }
}
