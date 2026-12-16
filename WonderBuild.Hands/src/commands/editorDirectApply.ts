import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';
import { ApplyMutationResultPayload, LocateMutationPayload } from '../ipc/types';
import { mutationTracker } from '../tracking/mutationTracker';
import { normalizeText as normalizeBaselineText } from '../core/baselineDiff';
import { locateInDocument, resolveTargetRange } from '../locator/vscodeLocator';
import { planEdit, verifyEdit } from '../core/editPlan';
import { toVsRange } from '../adapters/vscodeAdapter';
import { VerificationFailureStage } from '../core/astVerifier';
import { queryDocumentSymbols } from '../locator/lspSymbolProvider';
import { resolveWorkspaceUri, resolveStrictWorkspacePath } from '../utils/pathUtils';
import { logger } from '../core/logger';
import { traitsOf } from '../core/mutationActions';
import { DirectApplyReasons } from '../core/applyReasons';
import { EditTicket } from './editQueue';
import { handleDisarmMutation, checkWholeFileTarget, tryReadDiskText, unsavedChangesFailure, timeLimitReason, selectionOf } from './editorShared';

export type ApplyFailureStage =
  | 'Persist' | 'Locator' | 'Drift' | 'UnsavedChanges' | 'Validation' | 'EditorEdit' | 'Exception' | 'Revert' | 'TimeLimit'
  | VerificationFailureStage;

/** ApplyMutationResultPayload with the failure stage checked against the known stages. */
export type ApplyMutationResult = Omit<ApplyMutationResultPayload, 'failureStage'> & { failureStage?: ApplyFailureStage | null };

export function timeLimitFailure(): ApplyMutationResult {
  return { success: false, wasReverted: false, failureStage: 'TimeLimit', reason: timeLimitReason('applied') };
}

export async function applyMutationDirectly(payload: LocateMutationPayload, ticket: EditTicket = EditTicket.unlimited()): Promise<ApplyMutationResult> {
  logger.info('editorCommands', `=== Begin applyMutationDirectly [${payload.mutationId}] Action=${payload.action} ===`);

  // INVARIANT: past the time limit the apply changes nothing, not even the armed change: the next command (which may
  // have armed it) runs by then. Every change before the commit below checks the ticket right before it.
  if (!ticket.isLive) return timeLimitFailure();

  // Disarm any active tracking for this or other mutations first
  handleDisarmMutation();

  const traits = traitsOf(payload.action);

  if ((traits.action === 'CreateFile' || traits.action === 'DeleteFile') && !ticket.tryCommit()) {
    return timeLimitFailure();
  }

  if (traits.action === 'CreateFile') {
    return handleDirectCreateFileMutation(payload);
  }

  if (traits.action === 'DeleteFile') {
    return handleDirectDeleteFileMutation(payload);
  }

  let document: vscode.TextDocument | undefined;
  let editor: vscode.TextEditor | undefined;
  let originalText = '';
  let editApplied = false;
  // INVARIANT: the buffer is saved or reverted only while it holds exactly this text (what the edit left and the
  // verification checked). Both act on the whole buffer, so text changed meanwhile would be saved unchecked or lost.
  let appliedText: string | undefined;

  try {
    const uri = await resolveWorkspaceUri(payload.filePath);
    document = await vscode.workspace.openTextDocument(uri);
    if (!ticket.isLive) return timeLimitFailure();
    editor = await vscode.window.showTextDocument(document, { preview: false, preserveFocus: false });

    const reloaded = await reloadIfStaleOnDisk(editor, () => ticket.isLive);
    if (!ticket.isLive) return timeLimitFailure();
    if (!reloaded) {
      return {
        success: false,
        wasReverted: false,
        failureStage: 'Persist',
        reason: `Editor buffer for '${path.basename(document.fileName)}' is out of sync with the file on disk and could not be reloaded.`
      };
    }

    // Saving the verified edit would also save the user's unsaved work in this file, unasked.
    if (document.isDirty) {
      return unsavedChangesFailure(document.fileName);
    }

    originalText = document.getText();

    // 1. Strict Target Range Resolution (no approximate fallbacks allowed)
    let located;
    try {
      located = await locateInDocument(document, payload, { strict: true });
    } catch (locErr: unknown) {
      const locMsg = locErr instanceof Error ? locErr.message : String(locErr);
      logger.warn('editorCommands', `[DirectApply Locator Rejected] [${payload.mutationId}]: ${locMsg}`);

      // Best-effort non-strict reveal so user sees the approximate neighborhood
      try {
        const approx = await resolveTargetRange(document, payload, { strict: false });
        if (approx.range && ticket.isLive) {
          editor.selection = selectionOf(approx.range);
          editor.revealRange(editor.selection, vscode.TextEditorRevealType.InCenter);
        }
      } catch {
        // Ignore approximate reveal failure
      }

      return {
        success: false,
        wasReverted: false,
        failureStage: 'Locator',
        reason: locMsg
      };
    }

    // 2. Plan the edit in the core: conflict check, omitted-preamble check, the exact span and text
    const { resolution } = located;
    const plan = planEdit(located.snapshot, payload, resolution, 'direct');
    if (!plan.ok) {
      if (plan.revealRange && ticket.isLive) {
        editor.selection = selectionOf(plan.revealRange);
        editor.revealRange(editor.selection, vscode.TextEditorRevealType.InCenter);
      }
      return {
        success: false,
        wasReverted: false,
        failureStage: plan.stage,
        reason: plan.reason
      };
    }
    const effectiveRange = toVsRange(plan.locatedRange);
    const editRange = toVsRange(plan.editRange);
    const finalPayload = plan.text;
    // What the change replaces or deletes, as found (Inspection Focus's Before/After); an insertion replaces nothing.
    const replacedText = traits.isInsert ? undefined : document.getText(editRange);

    // 3. Capture Pre-Edit AST Snapshot
    const beforeSymbols = await queryDocumentSymbols(document.uri, 0);

    // 4. In-Memory Edit (DO NOT SAVE BEFORE VERIFICATION)

    // The range and the payload must come from originalText; the lookups above waited, and the buffer may have changed.
    if (document.getText() !== originalText || located.snapshot.getText() !== originalText) {
      logBufferChanged(payload.mutationId, 'before the edit', originalText, document.getText());
      return {
        success: false,
        wasReverted: false,
        failureStage: 'Drift',
        reason: `Conflict: '${path.basename(document.fileName)}' changed in the editor while the change was being located, so nothing was applied. Apply again.`
      };
    }

    // The last point where the apply can end without a trace: past the time limit, nothing is edited.
    if (!ticket.tryCommit()) return timeLimitFailure();

    editApplied = await editor.edit((editBuilder) => editBuilder.replace(editRange, finalPayload));
    const afterText = document.getText();
    if (editApplied) appliedText = afterText;
    editor.revealRange(new vscode.Range(editRange.start, editRange.start), vscode.TextEditorRevealType.InCenter);

    if (!editApplied) {
      return {
        success: false,
        wasReverted: false,
        failureStage: 'EditorEdit',
        reason: `Editor rejected direct edit for [${payload.mutationId}].`
      };
    }

    // 5. Post-Edit AST & Lexical Structural Verification
    const afterSymbols = await queryDocumentSymbols(document.uri, 180);

    const verification = verifyEdit(
      plan,
      payload,
      document.languageId,
      { text: originalText, symbols: beforeSymbols },
      { text: afterText, symbols: afterSymbols }
    );

    if (!verification.valid) {
      logger.error(
        'editorCommands',
        `[DirectApply AST/Syntax Revert] [${payload.mutationId}] Stage=${verification.failureStage}: ${verification.reason}`
      );

      const failure = await undoDirectEdit(
        document, { originalText, appliedText }, payload.mutationId,
        verification.failureStage ?? 'AstIntegrity', verification.reason ?? 'Verification failed.');

      // Highlight the intended range in the restored document so user sees where it tried to apply
      const safeEndLine = Math.min(effectiveRange.end.line, Math.max(0, document.lineCount - 1));
      const safeRange = new vscode.Range(
        new vscode.Position(Math.min(effectiveRange.start.line, safeEndLine), 0),
        document.lineAt(safeEndLine).range.end
      );
      editor.selection = new vscode.Selection(safeRange.start, safeRange.end);
      editor.revealRange(safeRange, vscode.TextEditorRevealType.InCenter);

      if (vscode.window?.showWarningMessage) {
        vscode.window.showWarningMessage(failure.wasReverted
          ? `Contrepoint Direct Apply Reverted: ${verification.reason}`
          : `Contrepoint Direct Apply: ${failure.reason}`);
      }

      return failure;
    }

    // 6. Verification Passed: Persist to Disk & Complete
    // The symbol query above waited; only the text that was verified is saved.
    if (document.getText() !== afterText) {
      logBufferChanged(payload.mutationId, 'before the save', afterText, document.getText());
      return {
        success: false,
        wasReverted: false,
        failureStage: 'UnsavedChanges',
        reason: `'${path.basename(document.fileName)}' changed in the editor while the change was being applied, so it was not saved. ` +
          'The edit is in the editor, unsaved: save it and mark the change done, or undo it and apply again.'
      };
    }

    if (!(await document.save())) {
      return undoDirectEdit(
        document, { originalText, appliedText }, payload.mutationId,
        'Persist', `Edit verified but '${path.basename(document.fileName)}' could not be saved to disk.`);
    }

    // Something run by the save (a save participant, another extension) may have taken the edit back out. The file is
    // saved by now, so nothing is undone: the change is reported as not applied.
    const savedText = document.getText();
    if (savedText !== afterText && saveDroppedEdit(originalText, afterText, savedText)) {
      logBufferChanged(payload.mutationId, 'during the save', afterText, savedText);
      return {
        success: false,
        wasReverted: savedText === originalText,
        failureStage: 'Persist',
        reason: `'${path.basename(document.fileName)}' was saved without the change: something run on save took the edit back out. ` +
          'Check the editor\'s save actions (format or code actions on save) and apply again.'
      };
    }

    const nextBaselineText = plan.nextBaselineText ?? normalizeBaselineText(document.getText());
    mutationTracker.armFromPayload(payload, document.uri, finalPayload, nextBaselineText);
    mutationTracker.complete(DirectApplyReasons.applied);
    logger.info('editorCommands', `Direct apply WORKED, verified & saved for [${payload.mutationId}]`);

    return {
      success: true,
      wasReverted: false,
      reason: 'Applied directly and verified AST integrity.',
      nextBaselineText,
      replacedText
    };
  } catch (err: unknown) {
    const msg = err instanceof Error ? err.message : String(err);
    logger.error('editorCommands', `Direct apply FAILED for [${payload.mutationId}]: ${msg}`);

    if (editApplied && editor && document) {
      return undoDirectEdit(document, { originalText, appliedText }, payload.mutationId, 'Exception', msg);
    }

    return {
      success: false,
      wasReverted: false,
      failureStage: 'Exception',
      reason: msg
    };
  }
}

/**
 * A failure result that says honestly whether the edit was undone: when the revert itself failed the file may still
 * hold the rejected edit, which the caller must not report as reverted.
 */
export function revertedFailure(reverted: boolean, failureStage: ApplyFailureStage, reason: string): ApplyMutationResult {
  return reverted
    ? { success: false, wasReverted: true, failureStage, reason: `[Reverted] ${reason}` }
    : { success: false, wasReverted: false, failureStage: 'Revert', reason: `${reason} The edit could not be reverted; check the file.` };
}

/**
 * Undoes a direct edit that failed and returns the failure. The undo replaces the whole buffer, so a buffer that no
 * longer holds exactly the applied text (typed in meanwhile, or changed by another extension) is left as it is.
 */
async function undoDirectEdit(
  document: vscode.TextDocument,
  texts: { originalText: string; appliedText: string | undefined },
  mutationId: string,
  failureStage: ApplyFailureStage,
  reason: string
): Promise<ApplyMutationResult> {
  const liveText = document.getText();
  if (texts.appliedText === undefined || liveText !== texts.appliedText) {
    logBufferChanged(mutationId, 'before the revert', texts.appliedText ?? texts.originalText, liveText);
    return {
      success: false,
      wasReverted: false,
      failureStage: 'Revert',
      reason: `${reason} '${path.basename(document.fileName)}' changed in the editor during the apply, so the edit was left there, unsaved, with those changes; undo it or fix the file.`
    };
  }

  const reverted = await revertDocumentToSnapshot(document, texts.originalText);
  return revertedFailure(reverted, failureStage, reason);
}

/** Shortest replaced code (whitespace aside) whose count in the file is telling; a shorter one takes the lines around it. */
const MIN_REAPPEARING_CODE = 8;

/** Most unchanged lines taken on each side of a short change to make it long enough to count. */
const MAX_CONTEXT_LINES = 3;

/**
 * True when the save took the edit back out, by either sign:
 * the saved text is the original again, whitespace and quote style aside, while the verified edit was more than
 * whitespace; or the lines the edit replaced are back (the saved file holds them more often than the edited text did)
 * and the lines it wrote are gone (held less often, or, for a deletion, there were none), whatever else the save hooks
 * changed. A short change is compared together with the unchanged lines around it, so it is long enough to count.
 * A save that only reformatted the edit (format on save, a quote style) keeps it: its replaced lines do not come back.
 */
export function saveDroppedEdit(originalText: string, editedText: string, savedText: string): boolean {
  const original = compactCode(originalText);
  const edited = compactCode(editedText);
  if (edited === original) return false; // a whitespace-only edit: nothing to tell from code
  if (compactCode(savedText) === original) return true;
  const saved = comparable(savedText);
  const editedComparable = comparable(editedText);
  if (saved === comparable(originalText) && editedComparable !== saved) return true;

  const { removed, added } = changedLines(originalText, editedText);
  const oldCode = comparable(removed);
  if (oldCode.length < MIN_REAPPEARING_CODE) return false;
  if (countOf(saved, oldCode) <= countOf(editedComparable, oldCode)) return false;

  const newCode = comparable(added);
  return newCode.length === 0 || countOf(saved, newCode) < countOf(editedComparable, newCode);
}

function compactCode(text: string): string {
  return text.replace(/\s+/g, '');
}

/** The code as a formatter could rewrite it: whitespace removed and every quote the same (a quote-style change). */
function comparable(text: string): string {
  return compactCode(text).replace(/['"`]/g, '"');
}

/**
 * What the edit removed and what it wrote: the lines between the two texts' shared first and last lines, with as many
 * shared lines around them (up to MAX_CONTEXT_LINES a side) as a short change needs to reach MIN_REAPPEARING_CODE.
 */
function changedLines(before: string, after: string): { removed: string; added: string } {
  const a = before.split(/\r?\n/);
  const b = after.split(/\r?\n/);
  let head = 0;
  while (head < a.length && head < b.length && a[head] === b[head]) head++;
  let tail = 0;
  while (tail < a.length - head && tail < b.length - head && a[a.length - 1 - tail] === b[b.length - 1 - tail]) tail++;

  let above = 0;
  let below = 0;
  const removed = () => a.slice(head - above, a.length - tail + below).join('\n');
  while (comparable(removed()).length < MIN_REAPPEARING_CODE && (above < Math.min(head, MAX_CONTEXT_LINES) || below < Math.min(tail, MAX_CONTEXT_LINES))) {
    if (above < Math.min(head, MAX_CONTEXT_LINES)) above++;
    if (below < Math.min(tail, MAX_CONTEXT_LINES)) below++;
  }
  return { removed: removed(), added: b.slice(head - above, b.length - tail + below).join('\n') };
}

/** Non-overlapping occurrences of a non-empty needle. */
function countOf(haystack: string, needle: string): number {
  let count = 0;
  for (let at = haystack.indexOf(needle); at >= 0; at = haystack.indexOf(needle, at + needle.length)) count++;
  return count;
}

/** Records that the buffer was not the text a direct apply expected, with where the two first differ. */
function logBufferChanged(mutationId: string, when: string, expected: string, actual: string): void {
  let at = 0;
  const shared = Math.min(expected.length, actual.length);
  while (at < shared && expected.charCodeAt(at) === actual.charCodeAt(at)) at++;
  logger.warn(
    'editorCommands',
    `[DirectApply BufferChanged] [${mutationId}] The buffer changed ${when}: expected ${expected.length} chars, found ${actual.length}, first difference at offset ${at}.`
  );
}

/** Restores the document; returns false when the restore itself failed. */
async function revertDocumentToSnapshot(document: vscode.TextDocument, originalText: string): Promise<boolean> {
  try {
    // A direct apply starts only from a clean document (equal to disk), so it is restored by reverting to disk:
    // re-editing and saving would leave a dirty, save-conflicted model behind when the save is refused, poisoning
    // every later apply.
    await vscode.commands.executeCommand('workbench.action.files.revert', document.uri);
    return document.getText() === originalText;
  } catch (revertErr) {
    logger.error('editorCommands', `Failed to restore document snapshot during revert: ${revertErr}`);
    return false;
  }
}

/**
 * Brings the buffer in line with the file on disk before it is edited, so verification runs on current text and the
 * save is not refused as a conflict. A file rewritten externally (e.g. by git) can leave a clean buffer with old text,
 * or a dirty buffer whose text equals disk (e.g. a refused save restored by hot exit); neither holds unsaved work, so
 * both are reverted to disk. VS Code only reverts dirty models, so a clean stale buffer first takes the disk text.
 * A dirty buffer that differs from disk is the user's unsaved work and is left alone. Returns false when still stale.
 * mayChange is asked before each change; once it says no, nothing more is changed (a buffer left dirty with the disk
 * text is the second case above, reverted by the next apply).
 */
export async function reloadIfStaleOnDisk(editor: vscode.TextEditor, mayChange: () => boolean = () => true): Promise<boolean> {
  const document = editor.document;
  if (document.uri.scheme !== 'file' || !fs.existsSync(document.uri.fsPath)) return true;

  // Non-UTF-8 files without a UTF-16 BOM (e.g. Windows-1252, Shift-JIS) cannot be compared as UTF-8: leave the
  // editor's own decoded buffer alone rather than overwriting it with mojibake and refusing every apply.
  const initialDisk = tryReadDiskText(document.uri.fsPath);
  if (initialDisk === undefined) return true;

  const inSync = (disk: string) => normalizeBaselineText(disk) === normalizeBaselineText(document.getText());
  if (document.isDirty ? !inSync(initialDisk) : inSync(initialDisk)) return true;

  logger.warn('editorCommands', `Buffer for ${document.fileName} is out of step with disk; reloading before apply.`);
  if (!mayChange()) return false;
  if (!document.isDirty) {
    const eol = document.eol === vscode.EndOfLine.CRLF ? '\r\n' : '\n';
    await editor.edit((b) => b.replace(fullDocumentRange(document), normalizeBaselineText(initialDisk).split('\n').join(eol)));
    if (!mayChange()) return false;
  }
  await vscode.commands.executeCommand('workbench.action.files.revert', document.uri);
  const afterDisk = tryReadDiskText(document.uri.fsPath);
  return !document.isDirty && (afterDisk === undefined || inSync(afterDisk));
}

function fullDocumentRange(document: vscode.TextDocument): vscode.Range {
  const lastLine = Math.max(0, document.lineCount - 1);
  return new vscode.Range(
    new vscode.Position(0, 0),
    document.lineCount > 0 ? document.lineAt(lastLine).range.end : new vscode.Position(0, 0)
  );
}

async function handleDirectCreateFileMutation(payload: LocateMutationPayload): Promise<ApplyMutationResult> {
  const uri = resolveStrictWorkspacePath(payload.filePath);
  const targetDir = vscode.Uri.file(path.dirname(uri.fsPath));

  if (!fs.existsSync(targetDir.fsPath)) {
    await vscode.workspace.fs.createDirectory(targetDir);
  }

  const target = checkWholeFileTarget(uri, payload);
  if (!target.success) return target;
  const finalPayload = payload.expectedReplacement ?? '';
  const encoded = new TextEncoder().encode(finalPayload);
  await vscode.workspace.fs.writeFile(uri, encoded);

  // INVARIANT: the file is created once it is written. Showing it is a courtesy: a failure there must not report the
  // change as not applied, or a retry would meet the file it already wrote.
  try {
    const document = await vscode.workspace.openTextDocument(uri);
    const editor = await vscode.window.showTextDocument(document, { preview: false, preserveFocus: false });
    const startPos = new vscode.Position(0, 0);
    editor.selection = new vscode.Selection(startPos, startPos);
    editor.revealRange(new vscode.Range(startPos, startPos), vscode.TextEditorRevealType.InCenter);

    try {
      await vscode.window.showTextDocument(editor.document, {
        viewColumn: editor.viewColumn,
        preserveFocus: false,
        selection: editor.selection
      });
      await vscode.commands.executeCommand('workbench.action.focusActiveEditorGroup');
    } catch {
      // Best-effort editor focus
    }
  } catch (err: unknown) {
    logger.warn('editorCommands', `Direct CreateFile wrote '${uri.fsPath}' for [${payload.mutationId}] but could not show it: ${err instanceof Error ? err.message : String(err)}`);
  }

  const nextBaselineText = normalizeBaselineText(finalPayload);
  mutationTracker.armFromPayload(payload, uri, finalPayload, nextBaselineText);
  mutationTracker.complete(DirectApplyReasons.fileCreated);
  logger.info('editorCommands', `Direct CreateFile completed for [${payload.mutationId}] in '${uri.fsPath}'.`);
  return { success: true, wasReverted: false, reason: 'File created and saved directly.', nextBaselineText };
}

async function handleDirectDeleteFileMutation(payload: LocateMutationPayload): Promise<ApplyMutationResult> {
  const uri = await resolveWorkspaceUri(payload.filePath);

  const current = checkWholeFileTarget(uri, payload);
  if (!current.success) return current;
  if (current.text !== undefined) {
    await vscode.workspace.fs.delete(uri, { useTrash: true });
    logger.info('editorCommands', `Direct DeleteFile moved '${uri.fsPath}' to trash.`);
  }

  mutationTracker.armFromPayload(payload, uri, '');
  mutationTracker.complete(DirectApplyReasons.fileDeleted);
  return { success: true, wasReverted: false, reason: 'File deleted directly.' };
}
