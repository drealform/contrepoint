import { extractBaseIdentifier } from '../core/locator/normalizedTextScanner';
import { normalizeSymbolPath } from '../core/symbolPath';

/** A document symbol as VS Code's language features give it (only what the search reads). */
export interface SearchSymbol {
  name: string;
  range: { start: { line: number; character: number }; end: { line: number; character: number } };
  selectionRange?: { start: { line: number; character: number } };
  children?: SearchSymbol[];
}

export interface ScopedSymbol<T extends SearchSymbol = SearchSymbol> {
  symbol: T;
  /** The dotted path of names, parameters and generic arguments left out ("Repo.Find"). */
  path: string;
}

/** Every symbol with its dotted path, parents before children. */
export function flattenSymbols<T extends SearchSymbol>(symbols: readonly T[], parentPath = ''): ScopedSymbol<T>[] {
  const result: ScopedSymbol<T>[] = [];
  for (const symbol of symbols) {
    const name = normalizeSymbolPath(symbol.name);
    const path = parentPath ? `${parentPath}.${name}` : name;
    result.push({ symbol, path });
    if (symbol.children && symbol.children.length > 0) result.push(...flattenSymbols(symbol.children as T[], path));
  }
  return result;
}

/**
 * What a document symbol provider answered, with dotted paths. A tree answer (DocumentSymbol: any element with a
 * selectionRange or children) goes through flattenSymbols unchanged. Only a flat SymbolInformation list (every element
 * has a location and none has a selectionRange or children) takes its containerName as the path's parent.
 */
export function flattenAnswer<T extends SearchSymbol>(symbols: readonly T[]): ScopedSymbol<T>[] {
  const isFlat = symbols.length > 0 && symbols.every((s) => {
    const x = s as unknown as { location?: unknown; selectionRange?: unknown; children?: unknown };
    return !!x.location && x.selectionRange === undefined && x.children === undefined;
  });
  if (!isFlat) return flattenSymbols(symbols);
  return symbols.map((symbol) => {
    const name = normalizeSymbolPath(symbol.name);
    const container = (symbol as unknown as { containerName?: unknown }).containerName;
    const parent = typeof container === 'string' && container.trim() ? normalizeSymbolPath(container.trim()) : '';
    return { symbol, path: parent ? `${parent}.${name}` : name };
  });
}

/**
 * The declarations in a file that a symbol path names, every overload: an exact dotted path, else a path the file
 * qualifies with namespaces, else (a bare member) the member name. Only one symbol path is taken, so two same-named
 * members of different types are never merged.
 */
export function findDeclarations<T extends SearchSymbol>(symbols: readonly ScopedSymbol<T>[], symbolPath: string): ScopedSymbol<T>[] {
  const wanted = normalizeSymbolPath(symbolPath);
  const wantedLower = wanted.toLowerCase();
  if (!wantedLower) return [];
  let matches = symbols.filter((s) => s.path.toLowerCase() === wantedLower);
  if (matches.length === 0) matches = symbols.filter((s) => s.path.toLowerCase().endsWith(`.${wantedLower}`));
  if (matches.length === 0 && !wanted.includes('.')) {
    const memberId = extractBaseIdentifier(wanted).toLowerCase();
    if (memberId) matches = symbols.filter((s) => extractBaseIdentifier(s.symbol.name).toLowerCase() === memberId);
  }
  if (matches.length === 0) return [];
  const chosen = matches[0].path.toLowerCase();
  return matches.filter((m) => m.path.toLowerCase() === chosen);
}

/**
 * A "Type.Member" or bare symbol as the workspace symbol search needs it: the member to search for, and the member's
 * and its container's base identifiers to match the results by.
 */
export function parseSymbol(symbol: string): { memberQuery: string; memberId: string; containerId: string } {
  const head = symbol.split('(')[0];
  const memberQuery = head.split('.').pop()?.trim() ?? '';
  const dot = head.lastIndexOf('.');
  return {
    memberQuery: memberQuery.split('<')[0].trim(),
    memberId: extractBaseIdentifier(memberQuery),
    containerId: dot > 0 ? extractBaseIdentifier(head.slice(0, dot)) : ''
  };
}

/** A workspace symbol result is the symbol asked for: its name, and its container when one was given. */
export function isDeclarationOf(name: string, containerName: string | undefined, memberId: string, containerId: string): boolean {
  if (!memberId || extractBaseIdentifier(name) !== memberId) return false;
  if (!containerId) return true;
  // A container may be qualified ("App.Services.OrderService"): its last part is the type.
  const container = (containerName ?? '').split('.').pop() ?? '';
  return extractBaseIdentifier(container) === containerId || extractBaseIdentifier(containerName ?? '') === containerId;
}
