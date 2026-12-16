import * as vscode from 'vscode';
import { ReferenceExcerpt, ReferenceExcerptsPayload, ReferenceExcerptsRequest } from '../ipc/types';
import { extractBaseIdentifier } from '../core/locator/normalizedTextScanner';
import { logger } from '../core/logger';
import { incompleteLanguageIndex, recheckLanguageIndexSoon } from './languageIndex';
import { findWorkspaceFiles } from './workspaceFiles';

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

/**
 * After a branch switch or a file move the language server answers from its old picture of the code for a while
 * (seconds to a minute on a large solution), naming files that are no longer there (2026-12-09: a declaration in
 * src/WonderBuild.Contracts/Ipc/IpcModels.cs right after the checkout moved it to src/WonderBuild.Core/Ipc). While a
 * location it gives points at a missing file, the lookup is asked again after pauses growing from `firstPauseMs`.
 * INVARIANT: `maxWaitMs` is one budget for the whole request, shared by every declaration and reference lookup: waited
 * per declaration, three stale ones outlasted the Brain's 30 s limit and the request lost every excerpt. A location
 * still stale then is found again in every existing file of that name, by its symbols or the identifier's text; a file
 * of no existing name was deleted, and is reported in the answer's skippedFiles.
 */
export const staleIndex = { maxWaitMs: 10_000, firstPauseMs: 500, maxPauseMs: 2_000 };

const RELOCATE_EXCLUDE = '**/{bin,obj,node_modules,.git}/**';
/** Files of one name read in place of a stale one: more is a common name (index.ts), searched in the first ones only. */
const RELOCATE_MAX_FILES = 10;

interface ReferenceSite {
  uri: vscode.Uri;
  line: number;
}

/**
 * Resolves each "Type.Member" (or bare member) through the language server's workspace symbols, asks its reference
 * provider for usages and returns verbatim excerpts around them (overlapping windows merged) with the enclosing member.
 * Symbols the language server does not know are reported as unresolved; nothing is guessed from text, except where its
 * index names a file that is no longer there (staleIndex).
 */
export async function handleFindReferenceExcerpts(request: ReferenceExcerptsRequest): Promise<ReferenceExcerptsPayload> {
  const excerpts: ReferenceExcerpt[] = [];
  const unresolvedSymbols: string[] = [];
  const files = new FileCheck();

  const declarationsBySymbol = await findAllDeclarations(request.symbols, files);
  for (const symbol of request.symbols) {
    const declarations = declarationsBySymbol.get(symbol) ?? [];
    if (declarations.length === 0) {
      unresolvedSymbols.push(symbol);
      continue;
    }

    const sites = await collectReferenceSites(parseSymbol(symbol).memberName, declarations, request.maxPerSymbol, files);
    excerpts.push(...(await buildExcerpts(symbol, sites, request.contextLines)));
  }

  const skippedFiles = files.skipped();
  logger.info('referenceExcerpts', `Resolved ${excerpts.length} excerpt(s); unresolved: [${unresolvedSymbols.join(', ')}]`
    + (skippedFiles.length > 0 ? `; not found anywhere: [${skippedFiles.join(', ')}]` : ''));
  // A symbol the index does not know may mean projects stopped loading: the status the answer carries is checked again.
  if (unresolvedSymbols.length > 0) recheckLanguageIndexSoon();
  const languageIndex = incompleteLanguageIndex();
  return languageIndex ? { excerpts, unresolvedSymbols, skippedFiles, languageIndex } : { excerpts, unresolvedSymbols, skippedFiles };
}

/**
 * Declarations of every symbol. Unresolved ones are retried while the language server may still be settling, and ones
 * the index names only in missing files while it may still be catching up (staleIndex); those are then found again by
 * file name and identifier.
 */
async function findAllDeclarations(symbols: string[], files: FileCheck): Promise<Map<string, vscode.Location[]>> {
  const found = new Map<string, vscode.Location[]>();
  let pending = [...new Set(symbols)];
  const startedAt = Date.now();
  let stalePause = staleIndex.firstPauseMs;
  for (let attempt = 1; ; attempt++) {
    const stale = new Map<string, vscode.Location[]>();
    for (const symbol of pending) {
      const { declarations, staleLocations } = await findDeclarations(symbol, files);
      if (declarations.length > 0) found.set(symbol, declarations);
      else if (staleLocations.length > 0) stale.set(symbol, staleLocations);
    }
    const resolvedNow = attempt > 1 ? pending.filter((symbol) => found.has(symbol)) : [];
    if (resolvedNow.length > 0) {
      logger.info('referenceExcerpts', `Resolved [${resolvedNow.join(', ')}] after waiting ${Date.now() - startedAt} ms for the language server.`);
    }
    pending = pending.filter((symbol) => !found.has(symbol));
    const now = Date.now();
    const settling = now - activatedAt < declarationSettling.windowMs && now - startedAt < declarationSettling.maxWaitMs;
    const catchingUp = stale.size > 0 && files.staleWaitLeft() > 0;
    if (pending.length === 0 || (!settling && !catchingUp)) {
      for (const [symbol, locations] of stale) {
        const relocated = await relocateDeclarations(symbol, locations, files);
        if (relocated.length > 0) found.set(symbol, relocated);
      }
      return found;
    }
    if (attempt === 1) {
      const reason = stale.size > 0 ? 'its index names files that are no longer there' : 'it may still be loading';
      logger.info('referenceExcerpts', `No declaration yet for [${pending.join(', ')}]; ${reason}, asking the language server again.`);
    }
    await delay(catchingUp ? Math.min(stalePause, files.staleWaitLeft()) : declarationSettling.pollMs);
    if (catchingUp) stalePause = Math.min(stalePause * 2, staleIndex.maxPauseMs);
  }
}

/** memberId and containerId are normalized for comparison (extractBaseIdentifier); memberName is the name as written. */
function parseSymbol(symbol: string): { memberQuery: string; memberName: string; memberId: string; containerId: string } {
  const memberQuery = symbol.split('(')[0].split('.').pop()?.trim() ?? '';
  const dot = symbol.split('(')[0].lastIndexOf('.');
  return {
    memberQuery,
    memberName: memberQuery.split('<')[0].trim(),
    memberId: extractBaseIdentifier(memberQuery),
    containerId: dot > 0 ? extractBaseIdentifier(symbol.slice(0, dot)) : ''
  };
}

/**
 * Name positions of the declarations matching the member (and its container, when given as "Type.Member"), and the
 * locations the index gave in files that no longer exist.
 */
async function findDeclarations(symbol: string, files: FileCheck): Promise<{ declarations: vscode.Location[]; staleLocations: vscode.Location[] }> {
  const { memberQuery, memberId, containerId } = parseSymbol(symbol);
  if (!memberId) return { declarations: [], staleLocations: [] };

  const infos = (await vscode.commands.executeCommand<vscode.SymbolInformation[]>('vscode.executeWorkspaceSymbolProvider', memberQuery)) ?? [];
  const matches = infos.filter(
    (info) => extractBaseIdentifier(info.name) === memberId && (!containerId || extractBaseIdentifier(info.containerName ?? '') === containerId)
  );

  const declarations: vscode.Location[] = [];
  const staleLocations: vscode.Location[] = [];
  for (const info of matches.slice(0, MAX_DECLARATIONS_PER_SYMBOL)) {
    if (await files.exists(info.location.uri)) declarations.push(await toNameLocation(info.location, memberId));
    else staleLocations.push(info.location);
  }
  return { declarations, staleLocations };
}

/** Declarations whose file the index still names at its old path, found in the one existing file of that name. */
async function relocateDeclarations(symbol: string, staleLocations: vscode.Location[], files: FileCheck): Promise<vscode.Location[]> {
  const { memberId, containerId } = parseSymbol(symbol);
  const relocated: vscode.Location[] = [];
  for (const location of staleLocations) {
    for (const uri of await files.relocate(location.uri)) {
      const symbols = flatten((await vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', uri)) ?? []);
      const declared = symbols.find(({ symbol: s, path }) => extractBaseIdentifier(s.name) === memberId
        && (!containerId || path.split('.').slice(-2, -1).some((parent) => extractBaseIdentifier(parent) === containerId)));
      if (!declared) continue;
      relocated.push({ uri, range: declared.symbol.selectionRange } as vscode.Location);
      logger.info('referenceExcerpts', `${symbol}: the index still names ${location.uri.fsPath}; found it in ${uri.fsPath} instead.`);
    }
  }
  return relocated.slice(0, MAX_DECLARATIONS_PER_SYMBOL);
}

/** Workspace symbol ranges may span the whole declaration; the reference provider needs the identifier position. */
async function toNameLocation(location: vscode.Location, memberId: string): Promise<vscode.Location> {
  const symbols = await vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', location.uri);
  const declared = flatten(symbols ?? []).find(
    ({ symbol }) => extractBaseIdentifier(symbol.name) === memberId && containsLine(symbol.range, location.range.start.line)
  );
  return declared ? { uri: location.uri, range: declared.symbol.selectionRange } as vscode.Location : location;
}

async function collectReferenceSites(memberName: string, declarations: vscode.Location[], maxPerSymbol: number, files: FileCheck): Promise<ReferenceSite[]> {
  const sites: ReferenceSite[] = [];
  const seen = new Set<string>();
  const add = (uri: vscode.Uri, line: number, declaration: vscode.Location): boolean => {
    const isDeclaration = uri.fsPath === declaration.uri.fsPath && line === declaration.range.start.line;
    const key = `${uri.fsPath}:${line}`;
    if (isDeclaration || seen.has(key)) return false;
    seen.add(key);
    sites.push({ uri, line });
    return sites.length >= maxPerSymbol;
  };

  for (const declaration of declarations) {
    const { references, staleFiles } = await findReferences(declaration, files);
    for (const reference of references) {
      if (add(reference.uri, reference.range.start.line, declaration)) return sites;
    }
    for (const staleFile of staleFiles) {
      for (const site of await relocateReferences(memberName, staleFile, files)) {
        if (add(site.uri, site.line, declaration)) return sites;
      }
    }
  }
  return sites;
}

/**
 * The reference provider's locations in existing files, asked again while some name a missing file (staleIndex), and
 * the missing files it still names when the wait ends.
 */
async function findReferences(declaration: vscode.Location, files: FileCheck): Promise<{ references: vscode.Location[]; staleFiles: vscode.Uri[] }> {
  let pause = staleIndex.firstPauseMs;
  for (;;) {
    const all = (await vscode.commands.executeCommand<vscode.Location[]>(
      'vscode.executeReferenceProvider', declaration.uri, declaration.range.start)) ?? [];
    const references: vscode.Location[] = [];
    const staleFiles = new Map<string, vscode.Uri>();
    for (const reference of all) {
      if (await files.exists(reference.uri)) references.push(reference);
      else staleFiles.set(reference.uri.fsPath, reference.uri);
    }
    if (staleFiles.size === 0 || files.staleWaitLeft() <= 0) {
      return { references, staleFiles: [...staleFiles.values()] };
    }
    logger.info('referenceExcerpts', `References name ${staleFiles.size} file(s) that are no longer there; asking the language server again.`);
    await delay(Math.min(pause, files.staleWaitLeft()));
    pause = Math.min(pause * 2, staleIndex.maxPauseMs);
  }
}

/**
 * The member's uses in the existing files of the stale file's name: the lines where its name appears as a word. Every
 * file of that name is read, so a caller is not missed when several exist; one with no use adds nothing.
 */
async function relocateReferences(memberName: string, staleFile: vscode.Uri, files: FileCheck): Promise<ReferenceSite[]> {
  const word = new RegExp(`\\b${memberName.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\b`);
  const sites: ReferenceSite[] = [];
  for (const uri of await files.relocate(staleFile)) {
    const document = await vscode.workspace.openTextDocument(uri);
    const before = sites.length;
    for (let line = 0; line < document.lineCount; line++) {
      if (word.test(document.lineAt(line).text)) sites.push({ uri, line });
    }
    logger.info('referenceExcerpts', `${memberName}: references in ${staleFile.fsPath}, which is no longer there, read by text from ${uri.fsPath} (${sites.length - before} line(s)).`);
  }
  return sites;
}

/**
 * One request's view of the files: existence and relocation, each file looked at once; the files found nowhere; and the
 * request's one budget for waiting on a stale index (staleIndex).
 */
class FileCheck {
  private readonly staleDeadline = Date.now() + staleIndex.maxWaitMs;
  private readonly existing = new Map<string, Promise<boolean>>();
  private readonly moved = new Map<string, Promise<vscode.Uri[]>>();
  private readonly notFound = new Set<string>();

  /** The milliseconds this request may still wait for a stale index to catch up (0 once its budget is spent). */
  staleWaitLeft(): number {
    return Math.max(0, this.staleDeadline - Date.now());
  }

  /** The stale paths no file of that name could replace: deleted files, whose uses are gone with them. */
  skipped(): string[] {
    return [...this.notFound];
  }

  exists(uri: vscode.Uri): Promise<boolean> {
    let known = this.existing.get(uri.fsPath);
    if (!known) {
      known = Promise.resolve(vscode.workspace.fs.stat(uri)).then(() => true, () => false);
      this.existing.set(uri.fsPath, known);
    }
    return known;
  }

  /** The existing files with the stale file's name (at most RELOCATE_MAX_FILES); none for a deleted file. */
  relocate(stale: vscode.Uri): Promise<vscode.Uri[]> {
    let known = this.moved.get(stale.fsPath);
    if (!known) {
      known = this.findByName(stale);
      this.moved.set(stale.fsPath, known);
    }
    return known;
  }

  private async findByName(stale: vscode.Uri): Promise<vscode.Uri[]> {
    const name = stale.fsPath.split(/[\\/]/).pop() ?? '';
    // A glob that matches the name; files whose name only looks alike (a wildcard stood for a [ or {) are dropped.
    const found = name ? await findWorkspaceFiles(fileNameGlob(name), RELOCATE_EXCLUDE, RELOCATE_MAX_FILES) : [];
    const candidates = found.filter((uri) => uri.fsPath.split(/[\\/]/).pop() === name);
    if (candidates.length === 0) {
      this.notFound.add(stale.fsPath);
      logger.warn('referenceExcerpts', `${stale.fsPath} is no longer there and no file of that name exists; its locations are skipped.`);
    }
    return candidates;
  }
}

/**
 * A findFiles glob for a file of exactly this name anywhere: the glob characters a name may hold ([id].tsx, {slug}.ts)
 * become one-character wildcards, as escaping them is not something every glob engine reads the same way; the caller
 * keeps only the files whose name is equal.
 */
export function fileNameGlob(name: string): string {
  return `**/${name.replace(/[[\]{}*?!]/g, '?')}`;
}

function delay(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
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
