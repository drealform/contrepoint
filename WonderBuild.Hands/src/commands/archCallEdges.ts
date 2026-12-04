import * as fs from 'fs';
import * as path from 'path';
import * as vscode from 'vscode';
import { ArchCallEdge, ArchCallEdgesPayload, ArchCallEdgesRequest, ArchCallEdgeTarget } from '../ipc/types';
import { extractBaseIdentifier } from '../core/locator/normalizedTextScanner';
import { logger } from '../core/logger';
import { normalizeSymbolPath } from '../core/symbolPath';

const DEFAULT_MAX_REFERENCES_PER_TARGET = 50;
/** The time budget of a request that names none; the Brain's ArchCallEdgesRequest.DefaultBudgetMs. */
export const DEFAULT_CALL_EDGES_BUDGET_MS = 8000;

/** The budget ran out while a target was being resolved: that target and the ones after it are skipped. */
class BudgetExpired extends Error {
  constructor() {
    super('call edges budget spent');
  }
}

interface ScopedSymbol {
  symbol: vscode.DocumentSymbol;
  path: string;
}

/**
 * Batched LSP symbol call-edge resolver (`workspace/getSymbolCallEdges`) for Architecture DAG L1-Exact
 * Reflexion Divergence. Each target resolves by identity: the declarations in its own file whose symbol path matches
 * (every overload), found through `vscode.executeDocumentSymbolProvider` (cached per file); the union of their
 * `vscode.executeReferenceProvider` references gives `{ callerFile, callerSymbol, targetFile, targetSymbol, line }`
 * tuples, catching even intra-class `MethodA() -> MethodB()` flow leaks. A target that fails (stale anchor, provider
 * error) is reported in `unresolvedTargets` without affecting the others.
 *
 * The request's `budgetMs` (default {@link DEFAULT_CALL_EDGES_BUDGET_MS}) bounds the work: targets run in order, none
 * starts once the budget is spent, and the one in flight is raced against what is left (`executeCommand` cannot be
 * cancelled, so a late answer is ignored and the abandoned target starts no further provider call). The payload then
 * carries the edges found so far, `truncated: true`, and the targets not resolved in `skippedTargets`.
 */
export async function handleGetSymbolCallEdges(request: ArchCallEdgesRequest): Promise<ArchCallEdgesPayload> {
  const targets = (Array.isArray(request?.targets) ? request.targets : []).filter(
    (t) => !!t && typeof t.symbolPath === 'string' && t.symbolPath.trim() !== ''
  );
  const maxPerTarget =
    typeof request?.maxReferencesPerTarget === 'number' && request.maxReferencesPerTarget > 0
      ? request.maxReferencesPerTarget
      : DEFAULT_MAX_REFERENCES_PER_TARGET;
  const budgetMs =
    typeof request?.budgetMs === 'number' && request.budgetMs > 0 ? request.budgetMs : DEFAULT_CALL_EDGES_BUDGET_MS;
  const deadline = Date.now() + budgetMs;
  const expired = () => Date.now() >= deadline;

  const edges: ArchCallEdge[] = [];
  const unresolvedTargets: string[] = [];
  const skippedTargets: string[] = [];
  let truncated = false;
  const seenEdges = new Set<string>();
  const docSymbolsCache = new Map<string, ScopedSymbol[]>();
  const roots = (vscode.workspace.workspaceFolders ?? []).map((f) => f.uri.fsPath).filter((r) => !!r);
  const skipFrom = (index: number) => {
    truncated = true;
    for (const t of targets.slice(index)) skippedTargets.push(`${t.filePath}:${t.symbolPath}`);
  };

  for (let i = 0; i < targets.length; i++) {
    const target = targets[i];
    const targetKey = `${target.filePath}:${target.symbolPath}`;
    const remaining = deadline - Date.now();
    if (remaining <= 0) {
      skipFrom(i);
      break;
    }

    try {
      const found = await withinBudget(resolveTarget(target, roots, maxPerTarget, docSymbolsCache, expired), remaining);
      if (!found) {
        unresolvedTargets.push(targetKey);
        continue;
      }
      for (const edge of found) {
        const edgeKey = `${edge.callerFile}|${edge.callerSymbol}|${edge.targetFile}|${edge.targetSymbol}|${edge.line}`.toLowerCase();
        if (seenEdges.has(edgeKey)) continue;
        seenEdges.add(edgeKey);
        edges.push(edge);
      }
    } catch (err) {
      if (err instanceof BudgetExpired) {
        skipFrom(i);
        break;
      }
      // One stale or broken anchor never costs the rest of the batch its edges.
      logger.warn('archCallEdges', `Call edges for ${targetKey} failed: ${err instanceof Error ? err.message : String(err)}`);
      unresolvedTargets.push(targetKey);
    }
  }

  logger.info(
    'archCallEdges',
    `Resolved ${edges.length} call edge(s) across ${targets.length} target(s); unresolved: ${unresolvedTargets.length}` +
      (truncated ? `; budget of ${budgetMs} ms spent, skipped: ${skippedTargets.length}` : '')
  );
  return { edges, unresolvedTargets, truncated, skippedTargets };
}

/** The work's result, or a BudgetExpired rejection after `ms`; the work's own late result or error is ignored. */
function withinBudget<T>(work: Promise<T>, ms: number): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const expiry = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new BudgetExpired()), ms);
  });
  // An abandoned target that fails later must not surface as an unhandled rejection.
  work.catch(() => undefined);
  return Promise.race([work, expiry]).finally(() => clearTimeout(timer));
}

/**
 * The target's edges, or null when its file or its declaration cannot be found. Provider errors propagate; once
 * `expired()` the target starts no further provider call.
 */
async function resolveTarget(
  target: ArchCallEdgeTarget,
  roots: string[],
  maxPerTarget: number,
  cache: Map<string, ScopedSymbol[]>,
  expired: () => boolean
): Promise<ArchCallEdge[] | null> {
  const targetUri = resolveTargetUri(target.filePath, roots);
  if (!targetUri) return null;

  const targetSymbols = await getFlattenedSymbolsCached(targetUri, cache);
  const declarations = findTargetSymbols(targetSymbols, target.symbolPath);
  if (declarations.length === 0) return null;

  const targetFsKey = normalizeFsKey(targetUri.fsPath);
  const normalizedTargetFile = toWorkspaceRelative(targetUri.fsPath, roots);
  const normalizedTargetSym = stripParams(target.symbolPath);
  const found: ArchCallEdge[] = [];
  const seenSites = new Set<string>();

  // Every overload of the symbol path is the same target: the union of their references, up to the cap.
  for (const declaration of declarations) {
    if (found.length >= maxPerTarget) break;
    if (expired()) throw new BudgetExpired();
    const namePosition = declaration.symbol.selectionRange?.start ?? declaration.symbol.range.start;
    const references =
      (await vscode.commands.executeCommand<vscode.Location[]>('vscode.executeReferenceProvider', targetUri, namePosition)) ?? [];

    for (const ref of references) {
      if (!ref?.uri || !ref.range) continue;
      const refFsKey = normalizeFsKey(ref.uri.fsPath);
      const line = ref.range.start.line;
      const siteKey = `${refFsKey}:${line}`;
      if (seenSites.has(siteKey)) continue;
      seenSites.add(siteKey);

      // Declarations, recursion and calls between overloads lie inside the target's own declarations: not edges.
      if (refFsKey === targetFsKey && declarations.some((d) => containsLine(d.symbol.range, line))) continue;

      if (expired()) throw new BudgetExpired();
      const callerSymbols = await getCallerSymbols(ref.uri, cache);
      const enclosing = enclosingName(callerSymbols, line);
      if (!enclosing) continue;

      found.push({
        callerFile: toWorkspaceRelative(ref.uri.fsPath, roots),
        callerSymbol: stripParams(enclosing),
        targetFile: normalizedTargetFile,
        targetSymbol: normalizedTargetSym,
        line: line + 1
      });
      if (found.length >= maxPerTarget) break;
    }
  }
  return found;
}

/**
 * The target's file: an absolute path as given; a relative one under the first workspace folder that holds it (a
 * multi-root workspace has anchors in any of its folders), else under the first folder.
 */
function resolveTargetUri(filePath: string, roots: string[]): vscode.Uri | null {
  if (typeof filePath !== 'string' || filePath.trim() === '') return null;
  const trimmed = filePath.trim();
  if (path.isAbsolute(trimmed) || /^[a-zA-Z]:[\\/]/.test(trimmed)) {
    return vscode.Uri.file(trimmed);
  }
  if (roots.length === 0) {
    return vscode.Uri.file(trimmed);
  }
  for (const root of roots) {
    const candidate = path.join(root, trimmed);
    if (fileExists(candidate)) return vscode.Uri.file(candidate);
  }
  return vscode.Uri.file(path.join(roots[0], trimmed));
}

function fileExists(fsPath: string): boolean {
  try {
    return fs.statSync(fsPath).isFile();
  } catch {
    return false;
  }
}

async function getFlattenedSymbolsCached(uri: vscode.Uri, cache: Map<string, ScopedSymbol[]>): Promise<ScopedSymbol[]> {
  const key = normalizeFsKey(uri.fsPath);
  const cached = cache.get(key);
  if (cached) return cached;

  const raw = (await vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', uri)) ?? [];
  const flattened = flatten(raw);
  cache.set(key, flattened);
  return flattened;
}

/** A caller file's symbols; a file whose provider fails (deleted, renamed) has none, so its references are skipped. */
async function getCallerSymbols(uri: vscode.Uri, cache: Map<string, ScopedSymbol[]>): Promise<ScopedSymbol[]> {
  try {
    return await getFlattenedSymbolsCached(uri, cache);
  } catch (err) {
    logger.warn('archCallEdges', `Symbols of ${uri.fsPath} unavailable: ${err instanceof Error ? err.message : String(err)}`);
    cache.set(normalizeFsKey(uri.fsPath), []);
    return [];
  }
}

/**
 * The declarations in the target file that the symbol path names, every overload: an exact dotted path, else a path
 * the file qualifies with namespaces, else (a bare member) the member name. Only one symbol path is taken, so two
 * same-named members of different types in the file are never merged.
 */
function findTargetSymbols(symbols: ScopedSymbol[], symbolPath: string): ScopedSymbol[] {
  const wanted = stripParams(symbolPath);
  const wantedLower = wanted.toLowerCase();
  if (!wantedLower) return [];

  // 1. Exact dotted path match (e.g. OrderService.MethodB)
  let matches = symbols.filter((s) => s.path.toLowerCase() === wantedLower);

  // 2. Suffix match when DocumentSymbol includes namespace prefix (e.g. App.OrderService.MethodB)
  if (matches.length === 0) {
    matches = symbols.filter((s) => s.path.toLowerCase().endsWith(`.${wantedLower}`));
  }

  // 3. Base identifier fallback for single-segment symbol paths
  if (matches.length === 0 && !wanted.includes('.')) {
    const memberId = extractBaseIdentifier(wanted).toLowerCase();
    if (memberId) {
      matches = symbols.filter((s) => extractBaseIdentifier(s.symbol.name).toLowerCase() === memberId);
    }
  }

  if (matches.length === 0) return [];
  const chosen = matches[0].path.toLowerCase();
  return matches.filter((m) => m.path.toLowerCase() === chosen);
}

function flatten(symbols: vscode.DocumentSymbol[], parentPath = ''): ScopedSymbol[] {
  const result: ScopedSymbol[] = [];
  for (const symbol of symbols) {
    const cleanName = stripParams(symbol.name);
    const fullPath = parentPath ? `${parentPath}.${cleanName}` : cleanName;
    result.push({ symbol, path: fullPath });
    if (symbol.children && symbol.children.length > 0) {
      result.push(...flatten(symbol.children, fullPath));
    }
  }
  return result;
}

function containsLine(range: vscode.Range, zeroBasedLine: number): boolean {
  return range.start.line <= zeroBasedLine && zeroBasedLine <= range.end.line;
}

/** Dotted path of the innermost symbol containing the 0-based line (flatten lists parents before children). */
function enclosingName(symbols: ScopedSymbol[], zeroBasedLine: number): string | null {
  let innermost: ScopedSymbol | undefined;
  for (const candidate of symbols) {
    if (containsLine(candidate.symbol.range, zeroBasedLine)) {
      innermost = candidate;
    }
  }
  return innermost?.path ?? null;
}

/** A path or name without parameters, generic arguments or type suffix, as the Brain compares them ("Repo<T>.Find(int)" -> "Repo.Find"). */
function stripParams(raw: string): string {
  return normalizeSymbolPath(raw);
}

function normalizeFsKey(fsPath: string): string {
  return fsPath.replace(/\\/g, '/').toLowerCase();
}

/** Workspace-relative path against the folder that holds the file (the longest, for nested folders). */
function toWorkspaceRelative(fsPath: string, roots: string[]): string {
  const posix = fsPath.replace(/\\/g, '/');
  let best = '';
  for (const root of roots) {
    const rootPosix = root.replace(/\\/g, '/').replace(/\/+$/, '') + '/';
    if (posix.toLowerCase().startsWith(rootPosix.toLowerCase()) && rootPosix.length > best.length) {
      best = rootPosix;
    }
  }
  return best ? posix.slice(best.length) : posix.replace(/^\/+/, '');
}

export type { ArchCallEdgeTarget };
