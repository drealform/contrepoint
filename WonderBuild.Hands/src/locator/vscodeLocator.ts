import * as vscode from 'vscode';
import { LocateMutationPayload } from '../ipc/types';
import { logger } from '../core/logger';
import { AnchorSearchOptions, SymbolResolutionResult, TargetRangeResolution } from '../core/locator/types';
import { resolveTargetRange as resolveTargetRangeInSnapshot, symbolLookupFor } from '../core/locator/anchorMatcher';
import { locateSymbolRange } from '../core/locator/symbolLocator';
import { TextSnapshot } from '../core/text';
import { snapshotOf } from '../adapters/vscodeAdapter';
import { tryResolveViaLsp } from './lspSymbolProvider';
import { hasKnownSymbolProvider } from './symbolProviderRegistry';

/**
 * VS Code's side of locating: run the language-server lookup the core asks for, snapshot the document after it, and
 * let the core decide. The core's warnings are shown here.
 */

export async function locateSymbolAstRange(
  document: vscode.TextDocument,
  targetSymbol: string,
  retries: number = 2,
  anchor?: string,
  fullSymbolReplacement?: string
): Promise<SymbolResolutionResult> {
  logger.info('symbolLocator', `Resolving '${targetSymbol}' | lang=${document.languageId}`);

  const astResult = await tryResolveViaLsp(document, targetSymbol, retries, anchor, fullSymbolReplacement);
  return locateSymbolRange(
    snapshotOf(document),
    { targetSymbol, anchor, fullSymbolReplacement },
    astResult,
    { symbolProviderKnown: hasKnownSymbolProvider(document.uri.fsPath) }
  );
}

export async function resolveTargetRange(
  document: vscode.TextDocument,
  payload: LocateMutationPayload,
  options?: AnchorSearchOptions
): Promise<TargetRangeResolution> {
  return (await locateInDocument(document, payload, options)).resolution;
}

/** Locates the change's target; also returns the snapshot it was located in, which the edit must be planned on. */
export async function locateInDocument(
  document: vscode.TextDocument,
  payload: LocateMutationPayload,
  options?: AnchorSearchOptions,
  quiet = false
): Promise<{ snapshot: TextSnapshot; resolution: TargetRangeResolution }> {
  const request = symbolLookupFor(payload, document.fileName);
  const symbolResult = request
    ? await locateSymbolAstRange(document, request.targetSymbol, 2, request.anchor, request.fullSymbolReplacement)
    : undefined;

  const snapshot = snapshotOf(document);
  const resolution = resolveTargetRangeInSnapshot(snapshot, payload, options, symbolResult);
  // A quiet lookup (reading the code for the Brain) shows nothing: the user did not ask for it here.
  for (const warning of quiet ? [] : resolution.warnings ?? []) {
    void vscode.window.showWarningMessage(warning);
  }
  return { snapshot, resolution };
}
