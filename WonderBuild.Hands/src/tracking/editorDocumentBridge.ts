// WonderBuild.Hands\src\tracking\editorDocumentBridge.ts
import * as vscode from 'vscode';
import { traitsOf } from '../core/mutationActions';
import { MutationStateMachine } from './mutationStateMachine';
import { MutationDisarmedEventPayload } from '../ipc/types';
import { arePathsEqual } from '../utils/pathUtils';
import { isSemanticMatch } from '../core/textMatcher';
import { findNormalizedAnchorRange } from '../core/locator/normalizedTextScanner';
import { snapshotOf } from '../adapters/vscodeAdapter';
import { armedPasteText, comparedLineCount, findIndentMismatch, IndentMismatch, IndentRepair, indentRepairs, leadingBlankLines } from '../core/indentationCheck';
import { logger } from '../core/logger';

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

/** The code with all whitespace removed: re-indenting or adding blank lines leaves it the same. */
function compactCode(text: string): string {
  return text.replace(/\s+/g, '');
}

/** How much of the code on each side of an armed deletion is kept at first (compactCode characters); doubled until unique. */
const DELETION_CONTEXT_CHARS = 24;

/**
 * An armed in-file deletion as the file held it (whitespace removed): its code, how often that code was found, the file's
 * length, and the join (deletionJoin) its removal leaves behind.
 */
interface ArmedDeletion {
  code: string;
  codeCount: number;
  length: number;
  join: string | null;
}

/** Null when the deleted code is only whitespace: the deletion then cannot be told from the text. */
function armedDeletionOf(document: vscode.TextDocument, range: vscode.Range): ArmedDeletion | null {
  if (document.lineCount < 1) return null;
  const code = compactCode(document.getText(range));
  if (code.length === 0) return null;
  const text = compactCode(document.getText());
  return { code, codeCount: countOf(text, code), length: text.length, join: deletionJoin(document, range, code) };
}

/** How much less than the deleted code's length the file may shrink by and still count (a formatter's additions). */
function shrinkTolerance(code: string): number {
  return Math.min(8, Math.floor(code.length / 4));
}

/** Non-overlapping occurrences of a non-empty needle. */
function countOf(haystack: string, needle: string): number {
  let count = 0;
  for (let at = haystack.indexOf(needle); at >= 0; at = haystack.indexOf(needle, at + needle.length)) count++;
  return count;
}

/**
 * What an armed in-file deletion leaves behind: the code just before it joined to the code just after it (whitespace
 * removed), as long a stretch of each as it takes for that join to be found nowhere in the file yet. Null when no
 * stretch is.
 */
function deletionJoin(document: vscode.TextDocument, range: vscode.Range, code: string): string | null {
  const lastLine = document.lineCount - 1;
  const before = compactCode(document.getText(new vscode.Range(0, 0, range.start.line, range.start.character)));
  const after = compactCode(document.getText(new vscode.Range(
    range.end.line, range.end.character, lastLine, document.lineAt(lastLine).range.end.character)));
  const whole = before + code + after;
  for (let chars = DELETION_CONTEXT_CHARS; ; chars *= 2) {
    const join = before.slice(-chars) + after.slice(0, chars);
    if (!whole.includes(join)) return join;
    if (chars >= before.length && chars >= after.length) return null;
  }
}

export class EditorDocumentBridge implements vscode.Disposable {
  private readonly savingToAdvance = new Set<vscode.TextDocument>();
  private readonly disposables: vscode.Disposable[] = [];
  private pastedRange: vscode.Range | null = null;
  /** Where the armed change was pasted, so its indentation is checked again at save; one warning per change. */
  private pasteCheck: { mutationId: string; startLine: number | null; warned: boolean } | null = null;
  /** The code the armed change replaces, kept in step with edits above it; only an edit touching it is the change. */
  private armedRange: vscode.Range | null = null;
  /** What an armed in-file deletion is checked against (armedDeletionOf); null when it was not kept. */
  private armedDeletion: ArmedDeletion | null = null;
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
    this.registerPasteProvider();

    context.subscriptions.push(this);
  }

  public resetPastedRange(): void {
    this.pastedRange = null;
    this.pasteCheck = null;
  }

  /**
   * document: the armed file as it is now. Given with the range of an in-file deletion, the code around that range is
   * kept, so the deletion counts only while the code before and after it meet with nothing between them; without it
   * any edit touching the range counts.
   */
  public setArmedRange(range: vscode.Range | null, document?: vscode.TextDocument): void {
    this.armedRange = range;
    this.armedDeletion = range && document ? armedDeletionOf(document, range) : null;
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

    if (traits.isDelete) {
      const deleted = this.isArmedCodeDeleted(e.document);
      if (deleted === null) {
        // The armed code was not kept: an in-file deletion is any modification of the highlighted code.
        if (e.contentChanges.some(touchesTarget)) {
          this.stateMachine.notifyPastedOrModified();
        }
      } else if (deleted) {
        this.stateMachine.notifyPastedOrModified();
      } else if (this.stateMachine.isMatchedEdit) {
        // The deletion was undone (or the code typed back): it is not done any more.
        this.stateMachine.resetMatchedEdit();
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
      this.checkPastedIndent(e.document, matched.text, target.mutationId, target.expectedPayload, start);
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

  /**
   * A paste over the armed change inserts the armed text when the clipboard holds the same code with other whitespace:
   * on Wayland the editor's own copy can fail, and the clipboard then holds the app's copy, not yet indented for its
   * place. One paste, one undo step. Any other clipboard text pastes as it is. (VS Code before 1.97 has no paste
   * providers; the indent repair below still applies there.)
   */
  private registerPasteProvider(): void {
    const languages = vscode.languages as Partial<typeof vscode.languages> | undefined;
    if (!languages || typeof languages.registerDocumentPasteEditProvider !== 'function' || !vscode.DocumentDropOrPasteEditKind) return;
    const kind = vscode.DocumentDropOrPasteEditKind.Text.append('contrepoint', 'armedChange');
    this.disposables.push(languages.registerDocumentPasteEditProvider({ scheme: 'file' }, {
      provideDocumentPasteEdits: async (document, ranges, dataTransfer) => {
        const target = this.stateMachine.currentTarget;
        if (!target || !this.isTargetFileDocument(document) || ranges.length !== 1) return undefined;
        const armedRange = this.armedRange;
        if (armedRange && !touches(ranges[0], armedRange)) return undefined;
        const clipboard = await dataTransfer.get('text/plain')?.asString();
        const text = armedPasteText(clipboard, target.expectedPayload);
        if (text === undefined) return undefined;
        logger.info('EditorDocumentBridge', `[${target.mutationId}] The clipboard held the change with other whitespace; pasted the armed text.`);
        return [new vscode.DocumentPasteEdit(text, 'Contrepoint: the armed change', kind)];
      }
    }, { providedPasteEditKinds: [kind], pasteMimeTypes: ['text/plain'] }));
  }

  /**
   * The pasted change matched the armed text with whitespace ignored; this compares its indentation, which that match
   * cannot see. A paste whose code is exactly the armed code but whose indentation differs gets the armed indentation
   * back, merged into the paste's own undo step (seen on Linux: the first line of a doc comment lost its indent, cause
   * unknown). Never when the code differs (the user's edit) or the user formats on paste (their formatter's choice).
   */
  private checkPastedIndent(
    document: vscode.TextDocument, pasted: string, mutationId: string, expected: string, start: vscode.Position
  ): void {
    // A paste starting mid-line cannot be read back line by line at save.
    this.pasteCheck = { mutationId, startLine: start.character === 0 ? start.line : null, warned: false };
    const mismatch = findIndentMismatch(pasted, expected);
    if (!mismatch) return;
    this.reportIndentMismatch(mutationId, mismatch, start.line + leadingBlankLines(pasted), 'in the paste itself');
    this.pasteCheck.warned = true;

    const formatOnPaste = vscode.workspace.getConfiguration('editor', document.uri).get<boolean>('formatOnPaste') === true;
    const repairs = start.character === 0 && !formatOnPaste ? indentRepairs(pasted, expected) : null;
    if (!repairs || repairs.length === 0) return;
    void this.restoreIndent(document, start.line, pasted, repairs, mutationId);
  }

  private async restoreIndent(
    document: vscode.TextDocument, startLine: number, pasted: string, repairs: IndentRepair[], mutationId: string
  ): Promise<void> {
    const pastedLines = pasted.split(/\r?\n|\r/);
    // Only lines still exactly as pasted: anything typed since is the user's.
    const stillPasted = repairs.every((r) => {
      const line = startLine + r.pastedLine;
      return line < document.lineCount && document.lineAt(line).text === pastedLines[r.pastedLine];
    });
    if (!stillPasted) {
      logger.info('EditorDocumentBridge', `[${mutationId}] Indentation not restored: the pasted lines changed meanwhile.`);
      return;
    }
    const editor = vscode.window.visibleTextEditors.find((ed) => ed.document === document);
    if (!editor) return;
    const applied = await editor.edit((builder) => {
      for (const r of repairs) {
        const line = startLine + r.pastedLine;
        builder.replace(new vscode.Range(line, 0, line, r.actualIndentLength), r.expectedIndent);
      }
    }, { undoStopBefore: false, undoStopAfter: true });
    logger.info('EditorDocumentBridge',
      `[${mutationId}] ${applied ? 'Restored' : 'Could not restore'} the armed indentation of ${repairs.length} pasted line(s).`);
  }

  /** At save: the pasted lines again, which shows an indent lost after the paste (another extension, a formatter). */
  private checkSavedIndent(doc: vscode.TextDocument): void {
    const check = this.pasteCheck;
    const target = this.stateMachine.currentTarget;
    if (!check || check.warned || check.startLine === null || !target || target.mutationId !== check.mutationId) return;
    const expected = target.expectedPayload;
    const first = check.startLine + leadingBlankLines(expected);
    const count = comparedLineCount(expected);
    if (count === 0 || first + count > doc.lineCount) return;
    const saved: string[] = [];
    for (let i = first; i < first + count; i++) saved.push(doc.lineAt(i).text);
    const mismatch = findIndentMismatch(saved.join('\n'), expected);
    if (mismatch) {
      this.reportIndentMismatch(check.mutationId, mismatch, first, 'after the paste, before the save');
      check.warned = true;
    }
  }

  /** Logged only: the paste is repaired (above) or the user sees the lines; the log keeps when and how for a report. */
  private reportIndentMismatch(mutationId: string, m: IndentMismatch, firstLine: number, when: string): void {
    const editorConfig = vscode.workspace.getConfiguration('editor');
    const fileLine = firstLine + m.line + 1;
    logger.warn('EditorDocumentBridge',
      `[${mutationId}] Indentation changed ${when}: line ${fileLine} has ${m.actualWidth} leading columns, the change has ` +
      `${m.expectedWidth}. Expected ${JSON.stringify(m.expectedLine)}, found ${JSON.stringify(m.actualLine)}. ` +
      `formatOnPaste=${editorConfig.get('formatOnPaste')}, autoIndentOnPaste=${editorConfig.get('autoIndentOnPaste')}, ` +
      `uptime=${Math.round(process.uptime())}s.`);
  }

  /**
   * For an armed in-file deletion: true once it is done, false otherwise (still there, typed back by an undo, or only
   * partly edited), null when that cannot be told (nothing was kept). Read from the whole text, so it does not depend on
   * the tracked range. Done when the code before and after it meet with nothing but whitespace between; and, when that
   * join was not unique or a formatter changed the code around it, when the deleted code is found fewer times than when
   * it was armed and the file shrank by about its length (a one-character change shrinks it by nothing).
   */
  private isArmedCodeDeleted(document: vscode.TextDocument): boolean | null {
    const armed = this.armedDeletion;
    if (armed === null || typeof document.getText !== 'function') return null;
    const text = compactCode(document.getText());
    if (armed.join !== null && text.includes(armed.join)) return true;
    return countOf(text, armed.code) < armed.codeCount && armed.length - text.length >= armed.code.length - shrinkTolerance(armed.code);
  }

  /** A save completes an armed in-file deletion only when its code is gone from the saved text. */
  private deletionStillDone(doc: vscode.TextDocument): boolean {
    const target = this.stateMachine.currentTarget;
    if (!target || !traitsOf(target.action).isDelete || this.isArmedCodeDeleted(doc) !== false) return true;
    this.stateMachine.resetMatchedEdit();
    return false;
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
    if (this.isTargetFileDocument(doc)) {
      // A diagnostic only: it must never stand in the save's way.
      try { this.checkSavedIndent(doc); } catch (err) { logger.warn('EditorDocumentBridge', `Indentation check at save failed: ${String(err)}`); }
    }
    if (this.savingToAdvance.has(doc) || !advanceOnSave() || !this.isTargetFileDocument(doc)) return;
    if (!this.deletionStillDone(doc)) return;
    this.stateMachine.notifyExplicitSave(doc.getText());
  }

  /** Saves the active editor; when it holds the armed change's edit, marks the change applied. */
  public async saveAndAdvance(): Promise<void> {
    const doc = vscode.window.activeTextEditor?.document;
    if (!doc || this.savingToAdvance.has(doc)) return;

    const target = this.isTargetFileDocument(doc) ? this.stateMachine.currentTarget : null;
    this.savingToAdvance.add(doc);
    try {
      if (await doc.save() && target && target === this.stateMachine.currentTarget && !doc.isDirty && this.deletionStillDone(doc)) {
        this.stateMachine.notifyExplicitSave(doc.getText());
      }
    } finally {
      this.savingToAdvance.delete(doc);
    }
  }
}
