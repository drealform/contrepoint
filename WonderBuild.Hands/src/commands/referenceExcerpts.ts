import * as vscode from 'vscode';
import { ReferenceExcerpt, ReferenceExcerptsPayload, ReferenceExcerptsRequest } from '../ipc/types';
import { extractBaseIdentifier } from '../core/locator/normalizedTextScanner';
import { logger } from '../core/logger';

const MAX_DECLARATIONS_PER_SYMBOL = 3;

/**
 * Right after a window opens, the C# server answers document symbols well before its workspace symbol search knows the
 * solution: in Cursor a lookup 13 s after the solution loaded still found nothing, and the rename left its caller behind.
 * Within this window after activation, symbols with no declaration are looked up again every `pollMs` until they resolve
 * or the window ends, and one request waits at most `maxWaitMs` (the Brain gives up on the call after 30 s). Later, an
 * unknown symbol is reported at once.
 */
export const declarationSettling = { windowMs: 60_000, maxWaitMs: 20_000, pollMs: 1_500 };
const activatedAt = Date.now();

interface ReferenceSite {
  uri: vscode.Uri;
  line: number;
}

/**
 * Resolves each "Type.Member" (or bare member) through the language server's workspace symbols, asks its reference
 * provider for usages and returns verbatim excerpts around them (overlapping windows merged) with the enclosing member.
 * Symbols the language server does not know are reported as unresolved; nothing is guessed from text.
 */
export async function handleFindReferenceExcerpts(request: ReferenceExcerptsRequest): Promise<ReferenceExcerptsPayload> {
  const excerpts: ReferenceExcerpt[] = [];
  const unresolvedSymbols: string[] = [];

  const declarationsBySymbol = await findAllDeclarations(request.symbols);
  for (const symbol of request.symbols) {
    const declarations = declarationsBySymbol.get(symbol) ?? [];
    if (declarations.length === 0) {
      unresolvedSymbols.push(symbol);
      continue;
    }

    const sites = await collectReferenceSites(declarations, request.maxPerSymbol);
    excerpts.push(...(await buildExcerpts(symbol, sites, request.contextLines)));
  }

  logger.info('referenceExcerpts', `Resolved ${excerpts.length} excerpt(s); unresolved: [${unresolvedSymbols.join(', ')}]`);
  return { excerpts, unresolvedSymbols };
}

/** Declarations of every symbol; unresolved ones are retried while the language server may still be settling. */
async function findAllDeclarations(symbols: string[]): Promise<Map<string, vscode.Location[]>> {
  const found = new Map<string, vscode.Location[]>();
  let pending = [...new Set(symbols)];
  const startedAt = Date.now();
  for (let attempt = 1; ; attempt++) {
    for (const symbol of pending) {
      const declarations = await findDeclarations(symbol);
      if (declarations.length > 0) found.set(symbol, declarations);
    }
    const resolvedNow = attempt > 1 ? pending.filter((symbol) => found.has(symbol)) : [];
    if (resolvedNow.length > 0) {
      logger.info('referenceExcerpts', `Resolved [${resolvedNow.join(', ')}] after waiting ${Date.now() - startedAt} ms for the language server.`);
    }
    pending = pending.filter((symbol) => !found.has(symbol));
    const now = Date.now();
    if (pending.length === 0 || now - activatedAt >= declarationSettling.windowMs || now - startedAt >= declarationSettling.maxWaitMs) {
      return found;
    }
    if (attempt === 1) {
      logger.info('referenceExcerpts', `No declaration yet for [${pending.join(', ')}]; the language server may still be loading, retrying.`);
    }
    await new Promise((resolve) => setTimeout(resolve, declarationSettling.pollMs));
  }
}

/** Name positions of the declarations matching the member (and its container, when given as "Type.Member"). */
async function findDeclarations(symbol: string): Promise<vscode.Location[]> {
  const memberQuery = symbol.split('(')[0].split('.').pop()?.trim() ?? '';
  const memberId = extractBaseIdentifier(memberQuery);
  if (!memberId) return [];

  const dot = symbol.split('(')[0].lastIndexOf('.');
  const containerId = dot > 0 ? extractBaseIdentifier(symbol.slice(0, dot)) : '';
  const infos = (await vscode.commands.executeCommand<vscode.SymbolInformation[]>('vscode.executeWorkspaceSymbolProvider', memberQuery)) ?? [];
  const matches = infos.filter(
    (info) => extractBaseIdentifier(info.name) === memberId && (!containerId || extractBaseIdentifier(info.containerName ?? '') === containerId)
  );

  const locations: vscode.Location[] = [];
  for (const info of matches.slice(0, MAX_DECLARATIONS_PER_SYMBOL)) {
    locations.push(await toNameLocation(info.location, memberId));
  }
  return locations;
}

/** Workspace symbol ranges may span the whole declaration; the reference provider needs the identifier position. */
async function toNameLocation(location: vscode.Location, memberId: string): Promise<vscode.Location> {
  const symbols = await vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', location.uri);
  const declared = flatten(symbols ?? []).find(
    ({ symbol }) => extractBaseIdentifier(symbol.name) === memberId && containsLine(symbol.range, location.range.start.line)
  );
  return declared ? { uri: location.uri, range: declared.symbol.selectionRange } as vscode.Location : location;
}

async function collectReferenceSites(declarations: vscode.Location[], maxPerSymbol: number): Promise<ReferenceSite[]> {
  const sites: ReferenceSite[] = [];
  const seen = new Set<string>();
  for (const declaration of declarations) {
    const references = (await vscode.commands.executeCommand<vscode.Location[]>(
      'vscode.executeReferenceProvider', declaration.uri, declaration.range.start)) ?? [];

    for (const reference of references) {
      const isDeclaration = reference.uri.fsPath === declaration.uri.fsPath && reference.range.start.line === declaration.range.start.line;
      const key = `${reference.uri.fsPath}:${reference.range.start.line}`;
      if (isDeclaration || seen.has(key)) continue;

      seen.add(key);
      sites.push({ uri: reference.uri, line: reference.range.start.line });
      if (sites.length >= maxPerSymbol) return sites;
    }
  }
  return sites;
}

async function buildExcerpts(symbol: string, sites: ReferenceSite[], contextLines: number): Promise<ReferenceExcerpt[]> {
  const byFile = new Map<string, ReferenceSite[]>();
  for (const site of sites) {
    byFile.set(site.uri.fsPath, [...(byFile.get(site.uri.fsPath) ?? []), site]);
  }

  const excerpts: ReferenceExcerpt[] = [];
  for (const fileSites of byFile.values()) {
    const document = await vscode.workspace.openTextDocument(fileSites[0].uri);
    const symbols = flatten((await vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', document.uri)) ?? []);
    for (const window of mergeWindows(fileSites.map((s) => s.line), contextLines, document.lineCount - 1)) {
      const lines: string[] = [];
      for (let line = window.start; line <= window.end; line++) lines.push(document.lineAt(line).text);
      excerpts.push({
        symbol,
        filePath: document.uri.fsPath,
        startLine: window.start + 1,
        endLine: window.end + 1,
        enclosingSymbol: enclosingName(symbols, window.firstReference),
        text: lines.join('\n')
      });
    }
  }
  return excerpts;
}

/** Context windows around reference lines (0-based), merged when they overlap or touch. */
export function mergeWindows(referenceLines: number[], contextLines: number, lastLine: number): { start: number; end: number; firstReference: number }[] {
  const windows: { start: number; end: number; firstReference: number }[] = [];
  for (const line of [...referenceLines].sort((a, b) => a - b)) {
    const start = Math.max(0, line - contextLines);
    const end = Math.min(lastLine, line + contextLines);
    const previous = windows[windows.length - 1];
    if (previous && start <= previous.end + 1) previous.end = Math.max(previous.end, end);
    else windows.push({ start, end, firstReference: line });
  }
  return windows;
}

interface ScopedSymbol {
  symbol: vscode.DocumentSymbol;
  path: string;
}

function flatten(symbols: vscode.DocumentSymbol[], parentPath = ''): ScopedSymbol[] {
  const result: ScopedSymbol[] = [];
  for (const symbol of symbols) {
    const path = parentPath ? `${parentPath}.${symbol.name.split('(')[0].trim()}` : symbol.name.split('(')[0].trim();
    result.push({ symbol, path });
    result.push(...flatten(symbol.children ?? [], path));
  }
  return result;
}

/** Dotted path of the innermost symbol containing the line (flatten lists parents before children). */
function enclosingName(symbols: ScopedSymbol[], line: number): string | null {
  let innermost: ScopedSymbol | undefined;
  for (const candidate of symbols) {
    if (containsLine(candidate.symbol.range, line)) innermost = candidate;
  }
  return innermost?.path ?? null;
}

function containsLine(range: vscode.Range, line: number): boolean {
  return range.start.line <= line && line <= range.end.line;
}
