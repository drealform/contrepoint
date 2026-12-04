import { SymbolKind } from './symbols';

/**
 * Symbol-path text, matched the way the Brain matches it (ArchSymbolUtilities.StripSignatureParameters): generic
 * argument lists are dropped wherever they are, dots inside parameter or argument lists never split a path, and a
 * dotted namespace name ("WonderBuild.Core") stands for that many path segments. Names stay case-sensitive, as in C#.
 */

/**
 * Removes every balanced `<…>` argument list ("Repo<T>.Find" -> "Repo.Find", "Map<string, List<int>>" -> "Map"). An
 * unbalanced `<` (an operator name such as "operator <") cuts the name there.
 */
export function removeGenericArguments(name: string): string {
  const first = name.indexOf('<');
  if (first < 0) return name;
  let depth = 0;
  let kept = '';
  for (const c of name) {
    if (c === '<') { depth++; continue; }
    if (c === '>' && depth > 0) { depth--; continue; }
    if (depth === 0) kept += c;
  }
  return (depth > 0 ? name.slice(0, first) : kept).trimEnd();
}

/** Splits a dotted path at the dots outside parameter, generic-argument and attribute lists. */
export function splitSymbolPath(symbolPath: string): string[] {
  const parts: string[] = [];
  let depth = 0;
  let start = 0;
  for (let i = 0; i < symbolPath.length; i++) {
    const c = symbolPath[i];
    if (c === '(' || c === '<' || c === '[') depth++;
    else if ((c === ')' || c === '>' || c === ']') && depth > 0) depth--;
    else if (c === '.' && depth === 0) {
      parts.push(symbolPath.slice(start, i));
      start = i + 1;
    }
  }
  parts.push(symbolPath.slice(start));
  return parts;
}

/** A name without its parameter list, generic arguments or type suffix ("Run(int x)" -> "Run", "Size : int" -> "Size"). */
export function bareSymbolName(name: string): string {
  let head = name;
  const paren = head.indexOf('(');
  if (paren >= 0) head = head.slice(0, paren);
  const colon = head.indexOf(' : ');
  if (colon >= 0) head = head.slice(0, colon);
  return removeGenericArguments(head).trim();
}

/** The bare segments of a dotted path ("Ns.Repo<T>.Find(System.String)" -> ["Ns", "Repo", "Find"]). */
export function symbolPathSegments(symbolPath: string): string[] {
  return splitSymbolPath(symbolPath).map(bareSymbolName).filter((s) => s.length > 0);
}

/** A dotted path without parameters, generic arguments or type suffixes ("Repo<T>.Find(int)" -> "Repo.Find"). */
export function normalizeSymbolPath(symbolPath: string): string {
  return symbolPathSegments(symbolPath).join('.');
}

/** The part of a document symbol the path walk reads. */
export interface PathSymbol<T> {
  name: string;
  kind: number;
  children?: readonly T[];
}

const CONTAINER_KINDS: ReadonlySet<number> = new Set([SymbolKind.Module, SymbolKind.Namespace, SymbolKind.Package]);

/**
 * The symbol at a dotted path ("RunChannels.BroadcastMapGenerated"): namespaces are looked through, a dotted namespace
 * name covers as many segments, and each segment matches a name without its parameters or generic arguments.
 * Otherwise the only symbol named like the last segment; undefined when there is none or several.
 */
export function findSymbolAtPath<T extends PathSymbol<T>>(symbols: readonly T[] | undefined, symbolPath: string): T | undefined {
  const segments = symbolPathSegments(symbolPath);
  if (!symbols || symbols.length === 0 || segments.length === 0) return undefined;

  const matchesAt = (nameSegments: string[], depth: number): boolean =>
    nameSegments.length > 0 &&
    depth + nameSegments.length <= segments.length &&
    nameSegments.every((s, i) => s === segments[depth + i]);

  const walk = (list: readonly T[], depth: number): T | undefined => {
    for (const sym of list) {
      const nameSegments = symbolPathSegments(sym.name);
      if (matchesAt(nameSegments, depth)) {
        const next = depth + nameSegments.length;
        if (next === segments.length) return sym;
        const deeper = walk(sym.children ?? [], next);
        if (deeper) return deeper;
      }
      if (CONTAINER_KINDS.has(sym.kind)) {
        const inside = walk(sym.children ?? [], depth);
        if (inside) return inside;
      }
    }
    return undefined;
  };

  const exact = walk(symbols, 0);
  if (exact) return exact;

  const last = segments[segments.length - 1];
  const named: T[] = [];
  const collect = (list: readonly T[]) => {
    for (const sym of list) {
      if (bareSymbolName(sym.name) === last) named.push(sym);
      collect(sym.children ?? []);
    }
  };
  collect(symbols);
  return named.length === 1 ? named[0] : undefined;
}
