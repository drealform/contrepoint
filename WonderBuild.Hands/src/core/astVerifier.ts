import { SymbolKind, SymbolNode } from './symbols';
import { BRACE_LANGUAGES } from './locator/braceScanner';
import { extractBaseIdentifier } from './locator/normalizedTextScanner';
import { isTypeSymbolKind } from './locator/symbolMatching';
import { MARKUP_LANGUAGES, markupTagBalance } from './locator/markupLocator';
import { traitsOf } from './mutationActions';

export interface DelimiterDelta {
  braceDelta: number;
  parenDelta: number;
  bracketDelta: number;
}

export interface FlattenedSymbolEntry {
  id: string;
  rawName: string;
  parentPath: string;
  fullKey: string;
  kind: SymbolKind;
  isTopLevel: boolean;
}

/** Why a post-edit check rejected an applied edit. */
export type VerificationFailureStage = 'SyntaxBalance' | 'AstIntegrity';

export interface PostEditVerificationResult {
  valid: boolean;
  failureStage?: VerificationFailureStage;
  reason?: string;
}

/**
 * Counts net (open - close) delimiter balance for '{}', '()', and '[]' outside comments and string literals.
 */
export function computeDelimiterDelta(text: string): DelimiterDelta {
  let braceDelta = 0;
  let parenDelta = 0;
  let bracketDelta = 0;

  let inSingleQuote = false;
  let inDoubleQuote = false;
  let inBacktick = false;
  let inLineComment = false;
  let inBlockComment = false;

  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    const next = text[i + 1];

    if (inLineComment) {
      if (ch === '\n') inLineComment = false;
      continue;
    }
    if (inBlockComment) {
      if (ch === '*' && next === '/') {
        inBlockComment = false;
        i++;
      }
      continue;
    }
    if (inSingleQuote) {
      if (ch === '\\') i++;
      else if (ch === "'") inSingleQuote = false;
      continue;
    }
    if (inDoubleQuote) {
      if (ch === '\\') i++;
      else if (ch === '"') inDoubleQuote = false;
      continue;
    }
    if (inBacktick) {
      if (ch === '\\') i++;
      else if (ch === '`') inBacktick = false;
      continue;
    }

    if (ch === '/' && next === '/') {
      inLineComment = true;
      i++;
      continue;
    }
    if (ch === '/' && next === '*') {
      inBlockComment = true;
      i++;
      continue;
    }
    if (ch === "'") {
      inSingleQuote = true;
      continue;
    }
    if (ch === '"') {
      inDoubleQuote = true;
      continue;
    }
    if (ch === '`') {
      inBacktick = true;
      continue;
    }

    if (ch === '{') braceDelta++;
    else if (ch === '}') braceDelta--;
    else if (ch === '(') parenDelta++;
    else if (ch === ')') parenDelta--;
    else if (ch === '[') bracketDelta++;
    else if (ch === ']') bracketDelta--;
  }

  return { braceDelta, parenDelta, bracketDelta };
}

export function flattenDocumentSymbols(
  symbols: SymbolNode[] | undefined,
  parentPath: string = '',
  isTopLevel: boolean = true
): FlattenedSymbolEntry[] {
  if (!symbols || symbols.length === 0) return [];
  const entries: FlattenedSymbolEntry[] = [];

  for (const sym of symbols) {
    const id = extractBaseIdentifier(sym.name) || sym.name.trim().toLowerCase();
    const fullKey = parentPath ? `${parentPath}.${id}` : id;

    entries.push({
      id,
      rawName: sym.name,
      parentPath,
      fullKey,
      kind: sym.kind,
      isTopLevel
    });

    if (sym.children && sym.children.length > 0) {
      entries.push(...flattenDocumentSymbols(sym.children, fullKey, false));
    }
  }

  return entries;
}

function countSelfNestedTypes(entries: FlattenedSymbolEntry[]): number {
  const byKey = new Map(entries.map((e) => [e.fullKey, e]));
  return entries.filter((e) => {
    const parent = e.parentPath ? byKey.get(e.parentPath) : undefined;
    return parent !== undefined && isTypeSymbolKind(e.kind) && isTypeSymbolKind(parent.kind) && parent.id === e.id;
  }).length;
}

export function verifyPostEditIntegrity(params: {
  languageId: string;
  beforeText: string;
  afterText: string;
  beforeSymbols: SymbolNode[] | undefined;
  afterSymbols: SymbolNode[] | undefined;
  targetSymbol?: string | null;
  action: string;
  /** Members of the replaced target must survive too, except those named like it (see SymbolResolutionResult.preserveMembers). */
  preserveTargetMembers?: boolean;
}): PostEditVerificationResult {
  const {
    languageId,
    beforeText,
    afterText,
    beforeSymbols,
    afterSymbols,
    targetSymbol,
    action,
    preserveTargetMembers
  } = params;

  // 1. Lexical Delimiter Balance Check (for C-family / brace languages)
  if (BRACE_LANGUAGES.has(languageId)) {
    const beforeDelims = computeDelimiterDelta(beforeText);
    const afterDelims = computeDelimiterDelta(afterText);

    if (beforeDelims.braceDelta !== afterDelims.braceDelta) {
      const diff = afterDelims.braceDelta - beforeDelims.braceDelta;
      const detail = diff > 0 ? `${diff} unclosed '{'` : `${Math.abs(diff)} extra '}'`;
      return {
        valid: false,
        failureStage: 'SyntaxBalance',
        reason: `Syntax balance failed: mutation introduced ${detail} in file.`
      };
    }

    if (beforeDelims.parenDelta !== afterDelims.parenDelta) {
      const diff = afterDelims.parenDelta - beforeDelims.parenDelta;
      const detail = diff > 0 ? `${diff} unclosed '('` : `${Math.abs(diff)} extra ')'`;
      return {
        valid: false,
        failureStage: 'SyntaxBalance',
        reason: `Syntax balance failed: mutation introduced ${detail} in file.`
      };
    }

    if (beforeDelims.bracketDelta !== afterDelims.bracketDelta) {
      const diff = afterDelims.bracketDelta - beforeDelims.bracketDelta;
      const detail = diff > 0 ? `${diff} unclosed '['` : `${Math.abs(diff)} extra ']'`;
      return {
        valid: false,
        failureStage: 'SyntaxBalance',
        reason: `Syntax balance failed: mutation introduced ${detail} in file.`
      };
    }
  }

  // 1b. Markup tag balance: an edit must not leave more (or fewer) unclosed elements than the file had.
  if (MARKUP_LANGUAGES.has(languageId)) {
    const diff = markupTagBalance(afterText) - markupTagBalance(beforeText);
    if (diff !== 0) {
      const detail = diff > 0 ? `${diff} unclosed element(s)` : `${Math.abs(diff)} extra closing tag(s)`;
      return {
        valid: false,
        failureStage: 'SyntaxBalance',
        reason: `Markup balance failed: mutation introduced ${detail} in file.`
      };
    }
  }

  // If full-file replacement or LSP did not provide symbols prior to edit, lexical check is sufficient
  const traits = traitsOf(action);
  if (traits.action === 'ReplaceFile' || !beforeSymbols || beforeSymbols.length === 0) {
    return { valid: true };
  }

  const beforeFlat = flattenDocumentSymbols(beforeSymbols);
  const afterFlat = flattenDocumentSymbols(afterSymbols);

  // 2. AST Collapse Check
  if (beforeFlat.length > 0 && afterFlat.length === 0) {
    return {
      valid: false,
      failureStage: 'AstIntegrity',
      reason: 'AST verification failed: document symbol tree collapsed after edit.'
    };
  }

  // 3a. A type nested directly in a same-named type is a compile error wherever members may share their type's name
  // (e.g. a whole-type replacement applied to its constructor); only nesting the edit introduced is rejected.
  if (countSelfNestedTypes(afterFlat) > countSelfNestedTypes(beforeFlat)) {
    return {
      valid: false,
      failureStage: 'AstIntegrity',
      reason: 'AST verification failed: edit nested a type inside a type of the same name.'
    };
  }

  const replaces = traits.action === 'ReplaceBlock' || traits.action === 'ReplaceSymbol';
  const targetId = targetSymbol ? extractBaseIdentifier(targetSymbol) : '';

  // Locate the target symbol entry in beforeFlat to identify its parent & children
  const matchedTargetBefore = targetId
    ? beforeFlat.find((s) => s.id === targetId || s.fullKey.endsWith(`.${targetId}`))
    : undefined;

  // 3. Target Symbol Survival Check (for Replace / Modify)
  if (
    matchedTargetBefore &&
    replaces
  ) {
    const targetStillExists = afterFlat.some((s) => s.id === matchedTargetBefore.id);
    // A rename replaces the target with a new symbol of the same kind under the same parent.
    const beforeKeys = new Set(beforeFlat.map((s) => s.fullKey));
    const replacedBySameKind = afterFlat.some(
      (s) => s.parentPath === matchedTargetBefore.parentPath && s.kind === matchedTargetBefore.kind && !beforeKeys.has(s.fullKey)
    );
    if (!targetStillExists && !replacedBySameKind) {
      return {
        valid: false,
        failureStage: 'AstIntegrity',
        reason: `AST verification failed: target symbol '${matchedTargetBefore.rawName}' disappeared from AST after edit.`
      };
    }
  }

  // 3b. A type replaced although the anchor named its same-name member must keep its other members: the code was meant
  // for that member, so a member it lacks was dropped by accident, not removed on purpose.
  if (preserveTargetMembers && matchedTargetBefore) {
    const memberPrefix = `${matchedTargetBefore.fullKey}.`;
    const afterKeys = new Set(afterFlat.map((s) => s.fullKey));
    const dropped = beforeFlat.filter((s) =>
      s.parentPath === matchedTargetBefore.fullKey && s.id !== matchedTargetBefore.id && s.fullKey.startsWith(memberPrefix) && !afterKeys.has(s.fullKey));
    if (dropped.length > 0) {
      return {
        valid: false,
        failureStage: 'AstIntegrity',
        reason: `AST verification failed: replacement of '${matchedTargetBefore.rawName}' was anchored on its same-name member ` +
          `but replaced the whole type and dropped existing member(s): ${dropped.map((s) => s.rawName).join(', ')}.`
      };
    }
  }

  // 4. Collateral Symbol Preservation Check (all sibling/unrelated symbols outside targetSymbol must survive)
  const afterKeyCounts = new Map<string, number>();
  for (const s of afterFlat) {
    afterKeyCounts.set(s.fullKey, (afterKeyCounts.get(s.fullKey) ?? 0) + 1);
  }

  const beforeKeyCounts = new Map<string, number>();
  for (const s of beforeFlat) {
    // Skip the target symbol itself and any inner symbols nested inside targetSymbol when targetSymbol is replaced/deleted
    if (matchedTargetBefore) {
      if (
        s.fullKey === matchedTargetBefore.fullKey ||
        s.fullKey.startsWith(`${matchedTargetBefore.fullKey}.`)
      ) {
        continue;
      }
    } else if (targetId && (s.id === targetId || s.parentPath.endsWith(targetId))) {
      continue;
    }

    beforeKeyCounts.set(s.fullKey, (beforeKeyCounts.get(s.fullKey) ?? 0) + 1);
  }

  for (const [fullKey, expectedCount] of beforeKeyCounts.entries()) {
    const actualCount = afterKeyCounts.get(fullKey) ?? 0;
    if (actualCount < expectedCount) {
      const sampleEntry = beforeFlat.find((s) => s.fullKey === fullKey);
      const displaySym = sampleEntry?.rawName ?? fullKey;
      return {
        valid: false,
        failureStage: 'AstIntegrity',
        reason: `AST verification failed: mutation corrupted or removed adjacent symbol '${displaySym}'.`
      };
    }
  }

  return { valid: true };
}
