import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';
import { LocateMutationPayload } from '../ipc/types';
import { mutationTracker } from '../tracking/mutationTracker';
import { assertFileUnchanged, hasBaseline } from '../core/driftValidator';
import { normalizeText as normalizeBaselineText } from '../core/baselineDiff';
import { toVsRange } from '../adapters/vscodeAdapter';
import { Range as CoreRange } from '../core/text';
import { findOpenFileDocument } from '../utils/pathUtils';
import { logger } from '../core/logger';
import { EDIT_TIME_LIMIT_MS } from './editQueue';

/** Why a command that ran out of time ended without changing anything. */
export function timeLimitReason(what: string): string {
  return `The editor took longer than ${EDIT_TIME_LIMIT_MS / 1000} s to locate the change, so it was not ${what}. Try again.`;
}

// Visual decorations for active staged mutation and file deletions
let activeMutationDecoration: vscode.TextEditorDecorationType | undefined;
let activeDeleteDecoration: vscode.TextEditorDecorationType | undefined;

export function getMutationDecoration(): vscode.TextEditorDecorationType {
  if (!activeMutationDecoration && vscode.window.createTextEditorDecorationType) {
    activeMutationDecoration = vscode.window.createTextEditorDecorationType({
      backgroundColor: new vscode.ThemeColor('editor.selectionHighlightBackground'),
      isWholeLine: false,
      overviewRulerColor: new vscode.ThemeColor('editorOverviewRuler.rangeHighlightForeground'),
      overviewRulerLane: vscode.OverviewRulerLane.Right
    });
  }
  return activeMutationDecoration!;
}

export function getDeleteDecoration(): vscode.TextEditorDecorationType {
  if (!activeDeleteDecoration && vscode.window.createTextEditorDecorationType) {
    activeDeleteDecoration = vscode.window.createTextEditorDecorationType({
      backgroundColor: new vscode.ThemeColor('diffEditor.removedTextBackground'),
      isWholeLine: true,
      overviewRulerColor: new vscode.ThemeColor('editorOverviewRuler.errorForeground'),
      overviewRulerLane: vscode.OverviewRulerLane.Right
    });
  }
  return activeDeleteDecoration!;
}

/** A VS Code selection over a range the core located. */
export function selectionOf(range: CoreRange): vscode.Selection {
  const vsRange = toVsRange(range);
  return new vscode.Selection(vsRange.start, vsRange.end);
}

export type WholeFileFailure = { success: false; wasReverted: false; failureStage: 'UnsavedChanges' | 'Drift'; reason: string };

export function unsavedChangesFailure(fileName: string): WholeFileFailure {
  return {
    success: false,
    wasReverted: false,
    failureStage: 'UnsavedChanges',
    reason: `'${path.basename(fileName)}' has unsaved changes in VS Code. Save or undo them, then apply again.`
  };
}

function driftFailure(err: unknown): WholeFileFailure {
  return { success: false, wasReverted: false, failureStage: 'Drift', reason: err instanceof Error ? err.message : String(err) };
}

/** Checks the file on disk and rejects unsaved editor changes before a whole-file operation. */
export function checkWholeFileTarget(uri: vscode.Uri, payload: LocateMutationPayload): WholeFileFailure | { success: true; text: string | undefined } {
  const open = findOpenFileDocument(uri.fsPath);
  if (open?.isDirty) return unsavedChangesFailure(uri.fsPath);
  if (!fs.existsSync(uri.fsPath)) return { success: true, text: undefined };

  const text = fs.readFileSync(uri.fsPath, 'utf8');
  const name = path.basename(uri.fsPath);
  try {
    if (!hasBaseline(payload) && open && normalizeBaselineText(open.getText()) !== normalizeBaselineText(text)) {
      throw new Error(`Conflict: '${name}' has changed on disk. Reopen the file and try again.`);
    }
    assertFileUnchanged(text, payload, name);
    if (payload.action === 'CreateFile' && text.length > 0) {
      if (!(payload.expectedReplacement ?? '').trim()) throw new Error(`Refused: CreateFile with no content would empty '${name}'.`);
      if (!hasBaseline(payload)) throw new Error(`Conflict: '${name}' already exists with content this change was not made from.`);
    }
  } catch (err: unknown) {
    return driftFailure(err);
  }
  return { success: true, text };
}

export function handleDisarmMutation(mutationId?: string, armSessionToken?: string | null): { success: boolean } {
  logger.info('editorCommands', `Disarming mutation [${mutationId ?? 'all'}]`);

  const success = mutationTracker.disarm(mutationId, armSessionToken);
  if (!success && mutationTracker.currentTarget) {
    // Another change is armed (its id or token differs): its highlight stays.
    logger.info('editorCommands', `Disarm of [${mutationId ?? 'all'}] refused: [${mutationTracker.currentTarget.mutationId}] is armed with another token.`);
    return { success };
  }

  clearMutationDecorations();
  return { success };
}

/** Removes the armed-change highlights from every visible editor. */
export function clearMutationDecorations(): void {
  const dec = getMutationDecoration();
  const deleteDec = getDeleteDecoration();
  for (const editor of vscode.window.visibleTextEditors) {
    if (dec) editor.setDecorations(dec, []);
    if (deleteDec) editor.setDecorations(deleteDec, []);
  }
}
