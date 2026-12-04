import * as path from 'path';

/**
 * File kinds (by extension) whose language server has returned document symbols during this session. VS Code cannot
 * say whether a symbol provider exists, so 0 symbols is ambiguous: for a kind seen with symbols it means the server is
 * not ready (wait, never guess); for a kind never seen with symbols it means the language has none.
 */
const _kindsWithSymbols = new Set<string>();

/** Waits before re-querying a file whose kind is known to have symbols but returned none (~20 s in total). */
export const languageServerWait = { delaysMs: [1000, 2000, 4000, 6000, 7000] };

function kindOf(filePath: string): string {
  return path.extname(filePath).toLowerCase();
}

export function recordSymbolsReturned(filePath: string, symbolCount: number): void {
  const kind = kindOf(filePath);
  if (symbolCount > 0 && kind) _kindsWithSymbols.add(kind);
}

export function hasKnownSymbolProvider(filePath: string): boolean {
  return _kindsWithSymbols.has(kindOf(filePath));
}

export function resetSymbolProviderRegistry(): void {
  _kindsWithSymbols.clear();
}
