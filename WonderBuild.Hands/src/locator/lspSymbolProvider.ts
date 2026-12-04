import * as path from 'path';
import * as vscode from 'vscode';
import { hasKnownSymbolProvider, languageServerWait, recordSymbolsReturned } from './symbolProviderRegistry';
import { logger } from '../core/logger';
import { SymbolNode } from '../core/symbols';
import { SymbolLookupRequest, SymbolResolutionResult } from '../core/locator/types';
import { matchSymbolInTree } from '../core/locator/symbolMatching';
import { snapshotOf } from '../adapters/vscodeAdapter';

/**
 * Asks VS Code's language server for the document's symbols and lets the core pick the target among them. Retries a
 * few times (the server may answer empty or without the target while it catches up), then, for a file kind that has
 * returned symbols before, waits for a server that is still loading rather than locating by text.
 */
export async function tryResolveViaLsp(
  document: vscode.TextDocument,
  targetSymbol: string,
  retries: number = 2,
  anchor?: string,
  fullSymbolReplacement?: string,
  waitForServer: boolean = true
): Promise<SymbolResolutionResult> {
  const request: SymbolLookupRequest = { targetSymbol, anchor, fullSymbolReplacement };
  let lastFailureReason = 'LSP returned no symbols.';
  let symbolsWithoutTarget: SymbolNode[] | undefined;
  let zeroSymbolAttempts = 0;

  for (let attempt = 0; attempt <= retries; attempt++) {
    try {
      const symbols = await queryDocumentSymbolTree(document.uri);

      symbolsWithoutTarget = undefined;
      recordSymbolsReturned(document.uri.fsPath, symbols?.length ?? 0);
      // The reasons are the core's wording (locateAndPlan uses the same), so a refusal reads alike in every editor;
      // the attempt count is VS Code's own retry loop and only goes to the log.
      if (!symbols || symbols.length === 0) {
        zeroSymbolAttempts++;
        lastFailureReason = 'LSP returned 0 document symbols.';
      } else {
        const match = matchSymbolInTree(snapshotOf(document), symbols, request);
        if (match.kind !== 'absent') return match.result;
        symbolsWithoutTarget = symbols;
        lastFailureReason = `Symbol '${targetSymbol}' not found in AST.`;
      }
    } catch (err) {
      lastFailureReason = `The language server failed: ${err}`;
    }
    logger.info('lspSymbolProvider', `Symbol lookup for '${targetSymbol}', attempt ${attempt + 1}/${retries + 1}: ${lastFailureReason}`);

    if (attempt < retries) {
      await new Promise((resolve) => setTimeout(resolve, 150 * (attempt + 1)));
    }
  }

  const noDocumentSymbols = zeroSymbolAttempts === retries + 1;
  if (noDocumentSymbols && waitForServer && hasKnownSymbolProvider(document.uri.fsPath)) {
    return waitForLanguageServer(document, targetSymbol, anchor, fullSymbolReplacement);
  }

  return {
    source: 'NONE',
    isDegradedSignatureOnly: false,
    reason: lastFailureReason,
    symbolsWithoutTarget,
    noDocumentSymbols
  };
}

/** The document's symbol tree from VS Code's language server; VS Code's DocumentSymbol already has the core's shape. */
export async function queryDocumentSymbolTree(uri: vscode.Uri): Promise<SymbolNode[] | undefined> {
  return vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', uri);
}

/** Like queryDocumentSymbolTree, optionally after a pause, and undefined instead of an error. */
export async function queryDocumentSymbols(uri: vscode.Uri, waitMsBeforeQuery: number = 0): Promise<SymbolNode[] | undefined> {
  if (waitMsBeforeQuery > 0) {
    await new Promise((resolve) => setTimeout(resolve, waitMsBeforeQuery));
  }
  try {
    return await queryDocumentSymbolTree(uri);
  } catch {
    return undefined;
  }
}

/**
 * This file kind has returned symbols before, so an empty answer means the language server is still loading (project
 * load, restart, file not yet in a project): wait for it rather than locating by text.
 */
async function waitForLanguageServer(
  document: vscode.TextDocument,
  targetSymbol: string,
  anchor?: string,
  fullSymbolReplacement?: string
): Promise<SymbolResolutionResult> {
  let waitedMs = 0;
  for (const delayMs of languageServerWait.delaysMs) {
    await new Promise((resolve) => setTimeout(resolve, delayMs));
    waitedMs += delayMs;
    const symbols = await queryDocumentSymbolTree(document.uri);
    if (symbols && symbols.length > 0) {
      logger.info('lspSymbolProvider', `Language server answered for ${document.uri.fsPath} after ${waitedMs} ms.`);
      return tryResolveViaLsp(document, targetSymbol, 0, anchor, fullSymbolReplacement, false);
    }
  }

  return {
    source: 'NONE',
    isDegradedSignatureOnly: false,
    reason: `The language server returned no symbols for this file after ${waitedMs} ms, although it has returned symbols for other '${path.extname(document.uri.fsPath)}' files this session; it is likely still loading.`
  };
}
