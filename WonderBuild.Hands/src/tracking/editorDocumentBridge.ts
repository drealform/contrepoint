// WonderBuild.Hands\src\tracking\editorDocumentBridge.ts
import * as vscode from 'vscode';
import { traitsOf } from '../core/mutationActions';
import { MutationStateMachine } from './mutationStateMachine';
import { MutationDisarmedEventPayload } from '../ipc/types';
import { arePathsEqual } from '../utils/pathUtils';
import { isSemanticMatch } from '../core/textMatcher';
import { findNormalizedAnchorRange } from '../core/locator/normalizedTextScanner';
import { snapshotOf } from '../adapters/vscodeAdapter';

/** Why Hands released an armed change on its own; sent to the Brain as MutationDisarmedEventPayload.reason. */
export type DisarmReason = 'DocumentClosed' | 'AnchorLost' | 'ClipboardFailed';

export type DisarmEmitter = (payload: MutationDisarmedEventPayload & { reason: DisarmReason }) => void;

/** Command that saves the active editor and marks the armed change applied, whatever `wb.advanceOnSave` says. */
export const SAVE_AND_ADVANCE_COMMAND = 'wb.saveAndAdvance';

/** Whether a plain save of the target file marks the armed change applied (default on). */
function advanceOnSave(): boolean {
  return vscode.workspace.getConfiguration('wb').get<boolean>('advanceOnSave', true) !== false;
}

/** True when the ranges overlap or meet (a paste at the caret right at the edge counts). */
function touches(a: vscode.Range, b: vscode.Range): boolean {
  return !a.end.isBefore(b.start) && !b.end.isBefore(a.start);
}

export class EditorDocumentBridge implements vscode.Disposable {
  private readonly savingToAdvance = new Set<vscode.TextDocument>();
  private readonly disposables: vscode.Disposable[] = [];
  private pastedRange: vscode.Range | null = null;
  /** The code the armed change replaces, kept in step with edits above it; only an edit touching it is the change. */
  private armedRange: vscode.Range | null = null;
  private fileWatcher: vscode.FileSystemWatcher | null = null;
  private disarmEmitter: DisarmEmitter | null = null;

  constructor(private readonly stateMachine: MutationStateMachine) {}

  public setDisarmEmitter(emitter: DisarmEmitter): void {
    this.disarmEmitter = emitter;
  }

  public register(context: vscode.ExtensionContext): void {
    // Watch for file deletion events across both workspace API and low-level FileSystemWatcher
    this.fileWatcher = vscode.workspace.createFileSystemWatcher('**/*');
    this.disposables.push(this.fileWatcher);
    this.fileWatcher.onDidDelete((uri) => this.checkFileDeleted(uri.fsPath));

    this.disposables.push(
      vscode.workspace.onDidChangeTextDocument((e) => this.onDocChanged(e)),
      vscode.window.onDidChangeTextEditorSelection((e) => this.onSelectionChanged(e)),
      vscode.workspace.onDidSaveTextDocument((doc) => this.onDocSaved(doc)),
      vscode.workspace.onDidDeleteFiles((e) => this.onFilesDeleted(e)),
      vscode.workspace.onDidCloseTextDocument((doc) => this.onDocClosed(doc)),
      vscode.commands.registerCommand(SAVE_AND_ADVANCE_COMMAND, () => this.saveAndAdvance())
    );

    context.subscriptions.push(this);
  }

  public resetPastedRange(): void {
    this.pastedRange = null;
  }

  public setArmedRange(range: vscode.Range | null): void {
    this.armedRange = range;
  }

  public dispose(): void {
    for (const d of this.disposables) {
      d.dispose();
    }
    this.disposables.length = 0;
  }

  /**
   * The armed file itself, by full path (drive-letter case and separators aside). Never by bare file name: another
   * index.ts or Program.cs, or a temp copy of the file, is not the target.
   */
  private isTargetDocument(docFileName: string): boolean {
    const target = this.stateMachine.currentTarget;
    return !!target && arePathsEqual(docFileName, target.filePath);
  }

  /**
   * The target file's own document. A diff side or git ref of it (the commit view's `git:` documents) shares its
   * fileName but is another document: closing or disposing one must not disarm the change, nor its text count as saved.
   */
  private isTargetFileDocument(doc: vscode.TextDocument): boolean {
    return doc.uri.scheme === 'file' && this.isTargetDocument(doc.fileName);
  }

  public onFilesDeleted(e: { files: readonly vscode.Uri[] }): void {
    if (!e || !Array.isArray(e.files)) return;
    for (const uri of e.files) {
      this.checkFileDeleted(uri.fsPath);
    }
  }

  private checkFileDeleted(filePath: string): void {
    const target = this.stateMachine.currentTarget;
    if (!target) return;

    if (traitsOf(target.action).action !== 'DeleteFile') return;

    if (this.isTargetDocument(filePath)) {
      this.stateMachine.complete('File deleted');
    }
  }

  private onDocClosed(doc: vscode.TextDocument): void {
    const target = this.stateMachine.currentTarget;
    if (!target || !this.isTargetFileDocument(doc)) return;

    const token = target.armSessionToken;
    const mutationId = target.mutationId;

    // Disarm state machine and decorations internally
    this.stateMachine.disarm(mutationId);

    // Notify Brain
    this.disarmEmitter?.({
      mutationId,
      armSessionToken: token ?? undefined,
      reason: 'DocumentClosed'
    });
  }

  private onDocChanged(e: vscode.TextDocumentChangeEvent): void {
    const target = this.stateMachine.currentTarget;
    if (!target || !this.isTargetFileDocument(e.document)) return;

    const traits = traitsOf(target.action);
    const armedRange = this.armedRange;
    this.shiftArmedRange(e.contentChanges);
    const touchesTarget = (c: vscode.TextDocumentContentChangeEvent) => !armedRange || touches(c.range, armedRange);

    // An in-file deletion is any modification of the highlighted code
    if (traits.isDelete) {
      if (e.contentChanges.some(touchesTarget)) {
        this.stateMachine.notifyPastedOrModified();
      }
      return;
    }

    if (traits.action === 'DeleteFile') {
      return;
    }

    // Check if pasted/applied snippet matches expected payload
    // A paste elsewhere in the file is not the change: the highlighted code would still be there.
    const matched = e.contentChanges.find((c) => touchesTarget(c) && isSemanticMatch(c.text, target.expectedPayload));
    if (matched) {
      const start = matched.range.start;
      const lines = matched.text.split('\n');
      const endLine = start.line + lines.length - 1;
      const endCol = lines.length === 1 ? start.character + matched.text.length : lines[lines.length - 1].length;

      this.pastedRange = new vscode.Range(start, new vscode.Position(endLine, endCol));
      this.stateMachine.notifyPastedOrModified();
      return;
    }

    if (this.stateMachine.isMatchedEdit) {
      // If the mutation was already pasted, check whether it was undone/removed (e.g. Ctrl+Z)
      let payloadStillPresent = false;
      if (this.pastedRange) {
        const currentPastedText = e.document.getText(this.pastedRange);
        payloadStillPresent = isSemanticMatch(currentPastedText, target.expectedPayload);
      }
      if (!payloadStillPresent && target.expectedPayload && target.expectedPayload.trim().length > 0) {
        // Fallback global check in case range shifted due to unrelated edits elsewhere in the file
        const payloadMatch = findNormalizedAnchorRange(snapshotOf(e.document), target.expectedPayload);
        payloadStillPresent = payloadMatch !== null;
      }

      if (!payloadStillPresent) {
        // The applied snippet was undone or overwritten; revert matched status
        this.pastedRange = null;
        this.stateMachine.resetMatchedEdit();

        // If the original anchor is also missing, disarm
        if (target.anchor && target.anchor.trim().length > 0) {
          const anchorMatch = findNormalizedAnchorRange(snapshotOf(e.document), target.anchor);
          if (!anchorMatch) {
            const token = target.armSessionToken;
            const mutationId = target.mutationId;
            this.stateMachine.disarm(mutationId);
            this.disarmEmitter?.({
              mutationId,
              armSessionToken: token ?? undefined,
              reason: 'AnchorLost'
            });
          }
        }
      }
    } else {
      // Snippet has NOT been pasted yet: passive anchor integrity check
      if (target.anchor && target.anchor.trim().length > 0) {
        const anchorMatch = findNormalizedAnchorRange(snapshotOf(e.document), target.anchor);
        if (!anchorMatch) {
          const token = target.armSessionToken;
          const mutationId = target.mutationId;

          this.stateMachine.disarm(mutationId);

          this.disarmEmitter?.({
            mutationId,
            armSessionToken: token ?? undefined,
            reason: 'AnchorLost'
          });
        }
      }
    }
  }

  /** Moves the armed range with edits above it and grows or shrinks it with edits inside it. */
  private shiftArmedRange(changes: readonly vscode.TextDocumentContentChangeEvent[]): void {
    let range = this.armedRange;
    if (!range) return;
    for (const c of changes) {
      const delta = c.text.split('\n').length - 1 - (c.range.end.line - c.range.start.line);
      if (delta === 0) continue;
      if (c.range.end.line < range.start.line) {
        range = new vscode.Range(range.start.line + delta, range.start.character, range.end.line + delta, range.end.character);
      } else if (c.range.start.line <= range.end.line) {
        range = new vscode.Range(range.start, new vscode.Position(Math.max(range.start.line, range.end.line + delta), range.end.character));
      }
    }
    this.armedRange = range;
  }

  private onSelectionChanged(e: vscode.TextEditorSelectionChangeEvent): void {
    if (!this.pastedRange || e.selections.length === 0) return;

    const caret = e.selections[0].active;
    if (caret.isBefore(this.pastedRange.start) || caret.isAfter(this.pastedRange.end)) {
      this.pastedRange = null;
    }
  }

  private onDocSaved(doc: vscode.TextDocument): void {
    if (this.savingToAdvance.has(doc) || !advanceOnSave() || !this.isTargetFileDocument(doc)) return;
    this.stateMachine.notifyExplicitSave(doc.getText());
  }

  /** Saves the active editor; when it holds the armed change's edit, marks the change applied. */
  public async saveAndAdvance(): Promise<void> {
    const doc = vscode.window.activeTextEditor?.document;
    if (!doc || this.savingToAdvance.has(doc)) return;

    const target = this.isTargetFileDocument(doc) ? this.stateMachine.currentTarget : null;
    this.savingToAdvance.add(doc);
    try {
      if (await doc.save() && target && target === this.stateMachine.currentTarget && !doc.isDirty) {
        this.stateMachine.notifyExplicitSave(doc.getText());
      }
    } finally {
      this.savingToAdvance.delete(doc);
    }
  }
}
