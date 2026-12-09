import { Position, Range, TextSnapshot } from '../text';
import { SymbolKind, SymbolNode } from '../symbols';
import { bareSymbolName } from '../symbolPath';
import { SymbolLookupRequest, SymbolResolutionResult } from './types';
import { extractBaseIdentifier, extractParentQualifier, findNormalizedAnchorRange } from './normalizedTextScanner';
import { findStatementTerminator, isAstRangeHealthy } from './braceScanner';

/**
 * Symbol kinds without a body. Some language servers (Roslyn) report only the declarator for these, so the range is
 * extended to the end of the declaration statement before it is checked and used.
 */
const STATEMENT_SYMBOL_KINDS = new Set<SymbolKind>([
  SymbolKind.Field,
  SymbolKind.Constant,
  SymbolKind.Event
]);
const MAX_STATEMENT_LINES = 40;

const TYPE_SYMBOL_KINDS = new Set<SymbolKind>([
  SymbolKind.Class,
  SymbolKind.Struct,
  SymbolKind.Interface,
  SymbolKind.Enum
]);

export function isTypeSymbolKind(kind: SymbolKind): boolean {
  return TYPE_SYMBOL_KINDS.has(kind);
}

export function extendToStatementEnd(document: TextSnapshot, range: Range): Range {
  const lastLine = Math.min(document.lineCount - 1, range.end.line + MAX_STATEMENT_LINES);
  const searchRange = new Range(range.start, document.lineAt(lastLine).range.end);
  const text = document.getText(searchRange).replace(/\r\n/g, '\n');
  const terminator = findStatementTerminator(text, document.languageId);
  if (terminator < 0) return range;

  const before = text.slice(0, terminator + 1);
  const lastNewline = before.lastIndexOf('\n');
  const end = lastNewline < 0
    ? new Position(range.start.line, range.start.character + before.length)
    : new Position(range.start.line + before.split('\n').length - 1, before.length - lastNewline - 1);
  return end.isAfter(range.end) ? new Range(range.start, end) : range;
}

export function findSymbolByName(
  symbols: SymbolNode[],
  rawTargetName: string
): SymbolNode | undefined {
  return findSymbolsByName(symbols, rawTargetName)[0];
}

/**
 * Every symbol whose base identifier matches, in document order with parents before their children. A qualified name
 * ("SafetyEffect.Apply") keeps only the matches declared directly in a symbol of that name, so a file where an
 * interface and several classes each declare Apply resolves to the named class's. When none sits in such a parent (the
 * qualifier is a namespace or was misspelled), all matches are kept. A type and its constructor ("Foo.Foo") are left
 * to pickSymbol's size rule: a kept type keeps its same-name members, so "Ns.Foo" still weighs the type against its
 * constructor (and keeps the member-preservation check). An explicit interface implementation ("IFoo.Run" declared in
 * a class) counts as in IFoo.
 */
export function findSymbolsByName(symbols: SymbolNode[], rawTargetName: string): SymbolNode[] {
  return matchByName(symbols, rawTargetName).kept.map((m) => m.symbol);
}

interface NameMatch {
  symbol: SymbolNode;
  parent: SymbolNode | undefined;
}

/** findSymbolsByName's matches: those kept, and every match before the qualifier narrowed them. */
function matchByName(symbols: SymbolNode[], rawTargetName: string): { kept: NameMatch[]; all: NameMatch[] } {
  const targetId = extractBaseIdentifier(rawTargetName);
  const matches: NameMatch[] = [];
  if (!targetId) return { kept: [], all: [] };

  const visit = (nodes: SymbolNode[], parent: SymbolNode | undefined) => {
    for (const sym of nodes) {
      if (extractBaseIdentifier(sym.name) === targetId) matches.push({ symbol: sym, parent });
      if (sym.children && sym.children.length > 0) visit(sym.children, sym);
    }
  };
  visit(symbols, undefined);

  const qualifier = extractParentQualifier(rawTargetName);
  if (qualifier && qualifier !== targetId) {
    const named = (m: NameMatch) =>
      (m.parent !== undefined && extractBaseIdentifier(m.parent.name) === qualifier) ||
      extractParentQualifier(m.symbol.name) === qualifier;
    const kept = new Set(matches.filter(named).map((m) => m.symbol));
    if (kept.size > 0) {
      return { kept: matches.filter((m) => kept.has(m.symbol) || (m.parent !== undefined && kept.has(m.parent))), all: matches };
    }
  }
  return { kept: matches, all: matches };
}

/**
 * The qualifier and the anchor disagree: the plan names one type's member ("SafetyEffect.Apply"), but its anchor occurs
 * once in the file, inside a same-name member of another type that the qualifier left out. The name wins; this returns
 * that other member's name ("StormEffect.Apply") so the user is told. Undefined when they agree, or the anchor is
 * absent, repeated or elsewhere.
 */
function anchorInOtherMatch(document: TextSnapshot, match: { kept: NameMatch[]; all: NameMatch[] }, anchor?: string): string | undefined {
  if (match.kept.length === match.all.length || !anchor?.trim()) return undefined;
  const span = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict: true });
  if (!span || (span.matchCount ?? 1) > 1) return undefined;
  const line = span.startPos.line;
  const contains = (s: SymbolNode) => s.range.start.line <= line && line <= s.range.end.line;
  if (match.kept.some((m) => contains(m.symbol))) return undefined;
  const other = match.all
    .filter((m) => contains(m.symbol))
    .reduce<NameMatch | undefined>((best, m) =>
      !best || m.symbol.range.end.line - m.symbol.range.start.line < best.symbol.range.end.line - best.symbol.range.start.line ? m : best, undefined);
  if (!other) return undefined;
  const name = bareSymbolName(other.symbol.name);
  return other.parent && !name.includes('.') ? `${bareSymbolName(other.parent.name)}.${name}` : name;
}

/**
 * Chooses among same-name overloads (symbols of the first match's kind): the innermost one containing the anchor's unique
 * match. A type and its constructor are not overloads: which one a plan means is ambiguous, and synthesis may emit either,
 * so the first match (the type) is kept. Without an anchor, or when it does not single one out, the first match is kept.
 */
export function pickSymbolByAnchor(
  document: TextSnapshot,
  candidates: SymbolNode[],
  anchor?: string
): SymbolNode | undefined {
  if (candidates.length <= 1 || !anchor?.trim()) return candidates[0];

  const span = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict: true });
  if (!span || (span.matchCount ?? 1) > 1) return candidates[0];

  const line = span.startPos.line;
  const kind = candidates[0].kind;
  const containing = candidates.filter((c) => c.kind === kind && c.range.start.line <= line && line <= c.range.end.line);
  if (containing.length === 0) return candidates[0];
  return containing.reduce((best, c) =>
    c.range.end.line - c.range.start.line < best.range.end.line - best.range.start.line ? c : best);
}

/**
 * Resolves a same-name clash. A type and a member named like it (a constructor in C#, Java, C++) are told apart for
 * full-symbol replacements by size alone: the member wins only when the replacement's line count is closer to the
 * member's than to the type's; otherwise the type wins (see isTypeChosenOverAnchoredMember for the contradictory case).
 * All other clashes are overloads, decided by the anchor.
 */
export function pickSymbol(
  document: TextSnapshot,
  candidates: SymbolNode[],
  anchor?: string,
  fullSymbolReplacement?: string
): SymbolNode | undefined {
  // A whole-symbol delete (empty code) has nothing to size: its anchor, the symbol's declaration line, names it
  if (fullSymbolReplacement === '') {
    return pickSymbolDeclaredAtAnchor(document, candidates, anchor) ?? pickSymbolByAnchor(document, candidates, anchor);
  }
  const type = candidates[0];
  if (type && fullSymbolReplacement !== undefined && isTypeSymbolKind(type.kind)) {
    const nearest = pickSymbolByAnchor(document, sameNameMembers(type, candidates), anchor);
    if (nearest && isCloserInSize(fullSymbolReplacement, nearest, type)) return nearest;
  }
  return pickSymbolByAnchor(document, candidates, anchor);
}

/**
 * For a delete, a type/constructor clash is decided by the anchor's first line: the candidate
 * whose header (attributes through its name) holds it is the one meant, e.g. 'public class X' picks the type and
 * 'public X()' the constructor. Undefined when the anchor is absent, ambiguous, or in no candidate's header.
 */
function pickSymbolDeclaredAtAnchor(
  document: TextSnapshot,
  candidates: SymbolNode[],
  anchor?: string
): SymbolNode | undefined {
  if (candidates.length <= 1 || !anchor?.trim()) return undefined;
  const span = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict: true });
  if (!span || (span.matchCount ?? 1) > 1) return undefined;
  const line = span.startPos.line;
  return candidates.find((c) => c.range.start.line <= line && line <= c.selectionRange.start.line);
}

/**
 * True when a full-symbol replacement's two locating signals contradict each other: the anchor uniquely sits inside a
 * member named like its type (a constructor), yet the code is sized like the whole type, so pickSymbol takes the type.
 * That is safe only if the code still carries the type's other members; the post-edit check enforces it for such picks.
 * Anything less certain (no anchor, an ambiguous anchor, an anchor outside the member) is not flagged.
 */
export function isTypeChosenOverAnchoredMember(
  document: TextSnapshot,
  candidates: SymbolNode[],
  anchor?: string,
  fullSymbolReplacement?: string
): boolean {
  const type = candidates[0];
  if (!type || fullSymbolReplacement === undefined || !isTypeSymbolKind(type.kind) || !anchor?.trim()) return false;

  const members = sameNameMembers(type, candidates);
  if (members.length === 0) return false;

  const span = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict: true });
  if (!span || (span.matchCount ?? 1) > 1) return false;

  const line = span.startPos.line;
  const member = members.find((m) => m.range.start.line <= line && line <= m.range.end.line);
  return member !== undefined && !isCloserInSize(fullSymbolReplacement, member, type);
}

function sameNameMembers(type: SymbolNode, candidates: SymbolNode[]): SymbolNode[] {
  return candidates.filter((c) =>
    !isTypeSymbolKind(c.kind) && type.range.start.line <= c.range.start.line && c.range.end.line <= type.range.end.line);
}

function isCloserInSize(replacement: string, member: SymbolNode, type: SymbolNode): boolean {
  const lines = replacement.split('\n').filter((l) => l.trim().length > 0).length;
  const span = (s: SymbolNode) => s.range.end.line - s.range.start.line + 1;
  return Math.abs(lines - span(member)) < Math.abs(lines - span(type));
}

/** The outcome of looking for the target in one answer of the language server. */
export type SymbolTreeMatch =
  | { kind: 'found'; result: SymbolResolutionResult }
  | { kind: 'unhealthy'; result: SymbolResolutionResult }
  | { kind: 'absent' };

/**
 * Looks for the requested symbol in a non-empty symbol tree: picks among same-name candidates, extends body-less
 * declarations to their statement end and accepts the range only when its braces are sound.
 */
export function matchSymbolInTree(document: TextSnapshot, symbols: SymbolNode[], request: SymbolLookupRequest): SymbolTreeMatch {
  const { targetSymbol, anchor, fullSymbolReplacement } = request;
  const byName = matchByName(symbols, targetSymbol);
  const candidates = byName.kept.map((m) => m.symbol);
  const found = pickSymbol(document, candidates, anchor, fullSymbolReplacement);
  if (!found) return { kind: 'absent' };

  const symbolRange = STATEMENT_SYMBOL_KINDS.has(found.kind) ? extendToStatementEnd(document, found.range) : found.range;
  const health = isAstRangeHealthy(document, symbolRange, found.kind);
  if (!health.healthy) {
    return {
      kind: 'unhealthy',
      result: { source: 'NONE', isDegradedSignatureOnly: false, reason: `AST found '${found.name}' but range is unhealthy: ${health.reason}` }
    };
  }
  return {
    kind: 'found',
    result: {
      range: new Range(new Position(symbolRange.start.line, 0), symbolRange.end),
      source: 'AST',
      isDegradedSignatureOnly: false,
      reason: `Resolved via LSP AST (${health.reason})`,
      symbolKind: found.kind,
      documentSymbol: found,
      preserveMembers: isTypeChosenOverAnchoredMember(document, candidates, anchor, fullSymbolReplacement) || undefined,
      anchorInOtherSymbol: anchorInOtherMatch(document, byName, anchor)
    }
  };
}
