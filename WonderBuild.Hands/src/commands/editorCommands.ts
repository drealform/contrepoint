import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';
import { LocateMutationPayload, LocateMutationResultPayload } from '../ipc/types';
import { mutationTracker } from '../tracking/mutationTracker';
import { assertFileUnchanged, hasBaseline } from '../core/driftValidator';
import { normalizeText as normalizeBaselineText } from '../core/baselineDiff';
import { locateInDocument } from '../locator/vscodeLocator';
import { planEdit } from '../core/editPlan';
import { toVsRange } from '../adapters/vscodeAdapter';
import { resolveWorkspaceUri, resolveStrictWorkspacePath } from '../utils/pathUtils';
import { logger } from '../core/logger';
import { traitsOf } from '../core/mutationActions';
import { EditTicket } from './editQueue';
import { checkWholeFileTarget, timeLimitReason, getMutationDecoration, getDeleteDecoration, handleDisarmMutation } from './editorShared';

export { handleDisarmMutation } from './editorShared';
export { findSymbolByPath, handleNavigateAndSelect } from './editorNavigation';
export { applyMutationDirectly, revertedFailure, reloadIfStaleOnDisk } from './editorDirectApply';
export type { ApplyFailureStage, ApplyMutationResult } from './editorDirectApply';

/**
 * The code the change would replace or delete as the file is now, found as Arm & Locate finds it but without showing,
 * selecting, copying or arming anything, and without warnings (Inspection Focus's Before/After before the change is
 * armed). Not found, an insertion or a whole-file creation or deletion: success false.
 */
export async function readReplacedText(payload: LocateMutationPayload): Promise<LocateMutationResultPayload> {
  const traits = traitsOf(payload.action);
  if (traits.isInsert || traits.action === 'CreateFile' || traits.action === 'DeleteFile') return { success: false };

  const uri = await resolveWorkspaceUri(payload.filePath);
  const document = await vscode.workspace.openTextDocument(uri);
  const { snapshot, resolution } = await locateInDocument(document, payload, { strict: false }, true);
  if (!resolution.range || resolution.isDegradedSignatureOnly) return { success: false };

  const plan = planEdit(snapshot, payload, resolution, 'arm');
  if (!plan.ok) return { success: false };
  return { success: true, replacedText: snapshot.getText(plan.editRange) };
}

/**
 * Locates the change, selects it and arms it. Returns the code it replaces or deletes as found (Inspection Focus's
 * Before/After); undefined for an insertion or a whole-file creation or deletion.
 */
export async function locateAndPrepareMutation(payload: LocateMutationPayload, ticket: EditTicket = EditTicket.unlimited()): Promise<string | undefined> {
  logger.info('editorCommands', `=== Begin locateAndPrepareMutation [${payload.mutationId}] Action=${payload.action} ===`);

  const traits = traitsOf(payload.action);

  // A new or deleted file is handled at once; only the located changes wait on the language server.
  if ((traits.action === 'CreateFile' || traits.action === 'DeleteFile') && !ticket.tryCommit()) {
    throw new Error(timeLimitReason('armed'));
  }

  if (traits.action === 'CreateFile') {
    await handleCreateFileMutation(payload);
    return undefined;
  }

  if (traits.action === 'DeleteFile') {
    await handleDeleteFileMutation(payload);
    return undefined;
  }

  try {
    const uri = await resolveWorkspaceUri(payload.filePath);
    const document = await vscode.workspace.openTextDocument(uri);
    // Past the time limit the next command may be running: an expired locate does not bring its file to the front.
    if (!ticket.isLive) throw new Error(timeLimitReason('armed'));
    const editor = await vscode.window.showTextDocument(document, { preview: false, preserveFocus: false });

    // 1. Locate (manual flow uses non-strict fallbacks with warnings) and plan the edit in the core
    const { snapshot, resolution } = await locateInDocument(document, payload, { strict: false });
    const isFullSymbol = traits.isWholeSymbol;

    // Popups wait for the commit below: a locate that ran out of time arms nothing, so it shows no warnings either.
    const warnings: string[] = [];

    // Warning when LSP fails on uncompilable code and degrades to signature selection
    if (resolution.range && resolution.isDegradedSignatureOnly && isFullSymbol) {
      logger.warn(
        'editorCommands',
        `[MANUAL ACTION REQUIRED] [${payload.mutationId}] Code is uncompilable and LSP could not determine the end of '${payload.targetSymbol}'. Selected signature at L${resolution.range.start.line + 1}. User must manually select the method body before pasting.`
      );
      warnings.push(
        `Contrepoint: Code is uncompilable—LSP could not find the end of '${payload.targetSymbol}'. Placed cursor on signature (Line ${resolution.range.start.line + 1}). Please select the full targeted class/method manually before pasting.`
      );
    }

    // 2. A whole-file replacement is checked against the file on disk (the core checks every other change's lines)
    if (traits.action === 'ReplaceFile') {
      const target = checkWholeFileTarget(uri, payload);
      if (!target.success) throw new Error(target.reason);
      if (target.text === undefined || normalizeBaselineText(target.text) !== normalizeBaselineText(snapshot.getText())) {
        throw new Error(`Conflict: '${path.basename(uri.fsPath)}' has changed on disk. Reopen the file and try again.`);
      }
    }

    const plan = planEdit(snapshot, payload, resolution, 'arm');
    if (!plan.ok) throw new Error(plan.reason);
    const uncheckable = uncheckableWarning(payload, traits);
    if (uncheckable) warnings.push(uncheckable);
    for (const warning of plan.warnings ?? []) {
      logger.warn('editorCommands', `[${payload.mutationId}] ${warning}`);
      warnings.push(warning);
    }

    // 3. The text to paste, and what the user selects: the replaced code, or the line an insertion goes before
    const selectionRange = toVsRange(plan.editRange);
    const finalPayload = plan.text;
    const replacedText = traits.isInsert ? undefined : snapshot.getText(plan.editRange);

    // Nothing is selected, copied, armed or warned about once the time limit has passed: the Brain has been told it was
    // not armed.
    if (!ticket.tryCommit()) throw new Error(timeLimitReason('armed'));
    for (const warning of warnings) void vscode.window.showWarningMessage(warning);

    // 4. Highlight & Focus (a delete is shown in the removed-code colour)
    const decoration = traits.isDelete ? getDeleteDecoration() : getMutationDecoration();
    if (decoration) {
      editor.setDecorations(decoration, [selectionRange]);
    }

    editor.selection = new vscode.Selection(selectionRange.start, selectionRange.end);
    editor.revealRange(editor.selection, vscode.TextEditorRevealType.InCenter);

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

    const selectedText = document.getText(editor.selection);
    const lineSpan = editor.selection.end.line - editor.selection.start.line + 1;
    logger.info(
      'editorCommands',
      `Selection WORKED for [${payload.mutationId}] | Source=${resolution.source} | Mode=${isFullSymbol ? (resolution.isDegradedSignatureOnly ? 'DegradedSignature' : 'FullSymbol') : 'Anchor'} | Lines=L${editor.selection.start.line + 1}-L${editor.selection.end.line + 1} (${lineSpan} lines, ${selectedText.length} chars) | Reason: ${resolution.reason ?? 'N/A'}`
    );

    if (traits.isDelete) {
      // Nothing to paste, so the user's clipboard is left alone; pasting would insert whatever it holds.
      void vscode.window.showWarningMessage(
        `Contrepoint: DELETE '${payload.targetSymbol ?? 'selection'}'. Press Delete to remove the highlighted code, then Ctrl+S. Do not paste.`);
    }

    // 5. Arm Tracker
    mutationTracker.armFromPayload(payload, document.uri, finalPayload, plan.nextBaselineText, selectionRange);
    if (!traits.isDelete) await copyArmedTextOrRelease(payload);

    mutationTracker.onAppliedOnce(payload.mutationId, () => {
      const dec = traits.isDelete ? getDeleteDecoration() : getMutationDecoration();
      if (dec) {
        editor.setDecorations(dec, []);
      }
    });
    return replacedText;
  } catch (err: unknown) {
    const msg = err instanceof Error ? err.message : String(err);
    logger.error('editorCommands', `Selection FAILED for [${payload.mutationId}]: ${msg}`);
    throw err;
  }
}

/** A failed copy disarms the change; the highlight already applied is cleared too, since nothing else would clear it. */
async function copyArmedTextOrRelease(payload: LocateMutationPayload): Promise<void> {
  try {
    await mutationTracker.copyArmedText();
  } catch (error) {
    handleDisarmMutation(payload.mutationId, payload.armSessionToken);
    throw error;
  }
}

/**
 * Without a baseline, edits made since the change was generated cannot be detected; the user is told before pasting.
 * Returns the warning to show (logged here), or undefined when there is nothing to say.
 */
function uncheckableWarning(payload: LocateMutationPayload, traits: ReturnType<typeof traitsOf>): string | undefined {
  if (hasBaseline(payload) || traits.isInsert) return undefined;
  logger.warn('editorCommands', `[${payload.mutationId}] No change baseline: edits made since the change was generated cannot be detected.`);
  return `Contrepoint: cannot check '${payload.targetSymbol || 'the target'}' for edits made after this change was generated. Check the highlighted code before pasting.`;
}
async function handleCreateFileMutation(payload: LocateMutationPayload): Promise<void> {
  const uri = resolveStrictWorkspacePath(payload.filePath);
  const targetDir = vscode.Uri.file(path.dirname(uri.fsPath));

  if (!fs.existsSync(targetDir.fsPath)) {
    await vscode.workspace.fs.createDirectory(targetDir);
  }

  const target = checkWholeFileTarget(uri, payload);
  if (!target.success) throw new Error(target.reason);
  if (target.text === undefined) {
    await vscode.workspace.fs.writeFile(uri, new Uint8Array(0));
    logger.info('editorCommands', `Created empty file on disk: ${uri.fsPath}`);
  }

  const document = await vscode.workspace.openTextDocument(uri);
  assertFileUnchanged(document.getText(), { ...payload, baselineText: target.text ?? '' }, path.basename(uri.fsPath));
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

  const finalPayload = payload.expectedReplacement ?? '';
  mutationTracker.armFromPayload(payload, uri, finalPayload);

  if (finalPayload.trim().length === 0) {
    // Nothing to paste: creating the empty file is the whole change, and the user's clipboard is left alone.
    mutationTracker.complete('Empty file created');
    logger.info('editorCommands', `Created empty file for [${payload.mutationId}] in '${uri.fsPath}'.`);
    return;
  }

  await copyArmedTextOrRelease(payload);
  mutationTracker.onAppliedOnce(payload.mutationId, () => {
    const dec = getMutationDecoration();
    if (dec) {
      editor.setDecorations(dec, []);
    }
  });

  logger.info('editorCommands', `Staged CreateFile for [${payload.mutationId}] in '${uri.fsPath}'. Clipboard armed.`);
}

async function handleDeleteFileMutation(payload: LocateMutationPayload): Promise<void> {
  const uri = await resolveWorkspaceUri(payload.filePath);
  const snapshot = checkWholeFileTarget(uri, payload);
  if (!snapshot.success) throw new Error(snapshot.reason);

  if (snapshot.text === undefined) {
    logger.warn('editorCommands', `File '${uri.fsPath}' already does not exist on disk. Completing mutation immediately.`);
    mutationTracker.armFromPayload(payload, uri, '');
    mutationTracker.complete('File already deleted');
    return;
  }

  const document = await vscode.workspace.openTextDocument(uri);
  assertFileUnchanged(document.getText(), { ...payload, baselineText: snapshot.text }, path.basename(uri.fsPath));
  const editor = await vscode.window.showTextDocument(document, { preview: false, preserveFocus: false });

  const fullRange = new vscode.Range(
    new vscode.Position(0, 0),
    document.lineCount > 0 ? document.lineAt(document.lineCount - 1).range.end : new vscode.Position(0, 0)
  );
  editor.selection = new vscode.Selection(fullRange.start, fullRange.end);
  editor.revealRange(fullRange, vscode.TextEditorRevealType.InCenter);

  const dec = getDeleteDecoration();
  if (dec) {
    editor.setDecorations(dec, [fullRange]);
  }

  try {
    await vscode.commands.executeCommand('workbench.files.action.showActiveFileInExplorer');
  } catch {
    // Non-essential if explorer view is not available
  }

  mutationTracker.armFromPayload(payload, uri, '');
  const armed = mutationTracker.currentTarget;

  mutationTracker.onAppliedOnce(payload.mutationId, () => {
    const deleteDec = getDeleteDecoration();
    if (deleteDec) {
      editor.setDecorations(deleteDec, []);
    }
  });

  const fileName = path.basename(uri.fsPath);
  void vscode.window.showWarningMessage(
    `Contrepoint: Delete '${fileName}'?`,
    'Move to Trash',
    'Skip'
  ).then(async (choice) => {
    if (choice === 'Move to Trash' && mutationTracker.currentTarget === armed) {
      try {
        const current = checkWholeFileTarget(uri, { ...payload, baselineText: snapshot.text });
        if (!current.success) throw new Error(current.reason);
        if (current.text !== undefined) await vscode.workspace.fs.delete(uri, { useTrash: true });
        logger.info('editorCommands', `Moved '${uri.fsPath}' to trash via action prompt.`);
        if (mutationTracker.currentTarget === armed) mutationTracker.complete('File deleted');
      } catch (err: unknown) {
        const msg = err instanceof Error ? err.message : String(err);
        logger.error('editorCommands', `Failed to delete file '${uri.fsPath}': ${msg}`);
        vscode.window.showErrorMessage(`Contrepoint: Failed to delete file: ${msg}`);
      }
    }
  });
}

export async function handleReplaceSelection(text?: string): Promise<{ newText: string }> {
  const editor = vscode.window.activeTextEditor;
  if (!editor) throw new Error('No active text editor.');

  const replacement = text ?? '';
  await editor.edit((editBuilder) => editBuilder.replace(editor.selection, replacement));
  return { newText: replacement };
}

export async function handleJumpAndPaste(params: any): Promise<{ newVersion: number }> {
  const filePath = params?.filePath;
  const targetLine = params?.targetLine ?? 1;
  const codeSnippet = params?.codeSnippet ?? '';

  if (!filePath) throw new Error('filePath is required for jumpAndPaste');

  // Absolute, or relative to a workspace folder, like every other request path.
  const uri = resolveStrictWorkspacePath(filePath);
  const document = await vscode.workspace.openTextDocument(uri);
  const editor = await vscode.window.showTextDocument(document, { preview: false });

  const lineIndex = Math.min(Math.max(0, targetLine - 1), Math.max(0, document.lineCount - 1));
  const pos = new vscode.Position(lineIndex, 0);

  await editor.edit((editBuilder) => editBuilder.insert(pos, codeSnippet));
  return { newVersion: document.version };
}

