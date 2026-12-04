import * as vscode from 'vscode';
import * as path from 'path';
import { ApplyMutationResultPayload, LocateMutationPayload } from '../ipc/types';
import { findNormalizedAnchorRange } from '../core/locator/normalizedTextScanner';
import { findSymbolAtPath } from '../core/symbolPath';
import { resolveTargetRange } from '../locator/vscodeLocator';
import { snapshotOf, toVsPosition } from '../adapters/vscodeAdapter';
import { resolveWorkspaceUri } from '../utils/pathUtils';
import { selectionOf } from './editorShared';

async function focusEditorGroupBestEffort(): Promise<void> {
  try {
    await vscode.commands.executeCommand('workbench.action.focusActiveEditorGroup');
  } catch {
    // Best-effort editor focus
  }
}

/**
 * The name range of the symbol at a dotted path ("RunChannels.BroadcastMapGenerated"); see findSymbolAtPath for the
 * matching rules (namespaces looked through, generic arguments and parameters ignored).
 */
export async function findSymbolByPath(document: vscode.TextDocument, symbolPath: string): Promise<vscode.Range | undefined> {
  let symbols: vscode.DocumentSymbol[] = [];
  try {
    symbols = (await vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', document.uri)) ?? [];
  } catch {
    symbols = [];
  }
  const found = findSymbolAtPath(symbols, symbolPath);
  return found ? (found.selectionRange ?? found.range) : undefined;
}

export async function handleNavigateAndSelect(params: any): Promise<{ success: boolean; navigatedLine?: number; reason?: string }> {
  const filePath = params?.filePath;
  const searchAnchor = params?.searchAnchor?.trim();
  const targetSymbol = params?.targetSymbol?.trim();
  const action = typeof params?.action === 'string' ? params.action.trim() : '';

  if (!filePath) throw new Error('filePath is required for navigateAndSelect');

  const uri = await resolveWorkspaceUri(filePath);
  const document = await vscode.workspace.openTextDocument(uri);
  const editor = await vscode.window.showTextDocument(document, { preview: false, preserveFocus: false });

  // 'Locate' (the Architecture tab's "Code" and anchor links): go to a symbol by its dotted path ("Type.Member"),
  // through the language server's document symbols; an empty path opens the file at the top.
  if (action === 'Locate') {
    const symbolPath = targetSymbol || searchAnchor || '';
    const range = symbolPath ? await findSymbolByPath(document, symbolPath) : new vscode.Range(0, 0, 0, 0);
    if (range) {
      editor.selection = new vscode.Selection(range.start, range.end);
      editor.revealRange(range, vscode.TextEditorRevealType.InCenterIfOutsideViewport);
      await focusEditorGroupBestEffort();
      return { success: true, navigatedLine: range.start.line + 1 };
    }
    return { success: false, reason: `Opened ${path.basename(uri.fsPath)} but did not find '${symbolPath}' in it.` };
  }

  if (action) {
    if (action === 'ReplaceFile' || action === 'DeleteFile') {
      const top = new vscode.Position(0, 0);
      editor.selection = new vscode.Selection(top, top);
      editor.revealRange(new vscode.Range(top, top), vscode.TextEditorRevealType.InCenter);
      await focusEditorGroupBestEffort();
      return { success: true, navigatedLine: 1 };
    }

    if (action !== 'CreateFile' && (searchAnchor || targetSymbol)) {
      try {
        const resolution = await resolveTargetRange(
          document,
          {
            mutationId: 'peek',
            filePath,
            action: action as LocateMutationPayload['action'],
            targetSymbol,
            anchor: searchAnchor ?? ''
          },
          { strict: false }
        );
        if (resolution.range) {
          editor.selection = selectionOf(resolution.range);
          editor.revealRange(editor.selection, vscode.TextEditorRevealType.InCenter);
          await focusEditorGroupBestEffort();
          return { success: true, navigatedLine: resolution.range.start.line + 1 };
        }
      } catch {
        // Fall through to normalized anchor/symbol search
      }
    }
  }

  // 1. Normalized anchor search across indentation and line breaks
  if (searchAnchor) {
    const span = findNormalizedAnchorRange(snapshotOf(document), searchAnchor);
    if (span) {
      editor.selection = new vscode.Selection(toVsPosition(span.startPos), toVsPosition(span.endPos));
      editor.revealRange(editor.selection, vscode.TextEditorRevealType.InCenter);
      await focusEditorGroupBestEffort();
      return { success: true, navigatedLine: span.startPos.line + 1 };
    }
  }

  // 2. Normalized targetSymbol search across lines
  if (targetSymbol) {
    const span = findNormalizedAnchorRange(snapshotOf(document), targetSymbol);
    if (span) {
      editor.selection = new vscode.Selection(toVsPosition(span.startPos), toVsPosition(span.startPos));
      editor.revealRange(editor.selection, vscode.TextEditorRevealType.InCenter);
      await focusEditorGroupBestEffort();
      return { success: true, navigatedLine: span.startPos.line + 1 };
    }
  }

  return { success: false, reason: 'Opened the file but found neither the anchor nor the symbol.' };
}

/** The step of a direct apply that failed; sent to the Brain as ApplyMutationResultPayload.failureStage. */
