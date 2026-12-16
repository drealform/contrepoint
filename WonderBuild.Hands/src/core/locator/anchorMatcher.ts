import * as path from 'path';
import { LocateMutationPayload } from '../../ipc/types';
import { logger } from '../logger';
import { traitsOf } from '../mutationActions';
import { Position, Range, TextSnapshot } from '../text';
import { SymbolKind, SymbolNode } from '../symbols';
import {
  AnchorSearchOptions,
  ResolutionSource,
  SymbolLookupRequest,
  SymbolResolutionResult,
  TargetRangeResolution,
  MatchSpan
} from './types';
import { findNormalizedAnchorRange } from './normalizedTextScanner';
import { isAstRangeHealthy } from './braceScanner';
import { isTypeSymbolKind } from './symbolMatching';
import { startIncludingDocComment } from '../symbolPreamble';

/** Sources precise enough for strict direct apply. */
const TRUSTED_SOURCES: ReadonlySet<ResolutionSource> = new Set<ResolutionSource>(['AST', 'MARKUP', 'ANCHOR']);

export { AnchorSearchOptions, TargetRangeResolution, MatchSpan, findNormalizedAnchorRange };

/**
 * Determines whether a target is a file-root target (e.g. imports, usings, file-level declarations)
 * rather than an AST code symbol.
 */
export interface FileLevelAnalysisResult {
  isFileLevel: boolean;
  warning?: string;
}

/**
 * File-level targets (imports, usings, top-level code) name the file itself as their symbol, extension included; an
 * empty symbol is treated the same way.
 */
export function analyzeFileLevelConsistency(
  payload: LocateMutationPayload,
  documentFileName: string
): FileLevelAnalysisResult {
  const docName = documentFileName || payload.filePath || '';
  const rawSymbol = payload.targetSymbol?.trim();
  return { isFileLevel: !rawSymbol || path.basename(rawSymbol).toLowerCase() === path.basename(docName).toLowerCase() };
}

/**
 * Determines whether a target is a file-root target (e.g. imports, usings, file-level declarations)
 * rather than an AST code symbol.
 */
export function isFileLevelTarget(
  payload: LocateMutationPayload,
  documentFileName: string
): boolean {
  return analyzeFileLevelConsistency(payload, documentFileName).isFileLevel;
}

export function computeFullDocumentRange(document: TextSnapshot): Range {
  const lastLine = Math.max(0, document.lineCount - 1);
  const endChar = document.lineCount > 0 ? document.lineAt(lastLine).text.length : 0;
  return new Range(new Position(0, 0), new Position(lastLine, endChar));
}

/**
 * The symbol lookup a change needs before its range can be resolved, or undefined when it needs none (a whole-file
 * replacement, or a file-level target such as usings). The editor runs the lookup and passes its result to
 * resolveTargetRange.
 */
export function symbolLookupFor(payload: LocateMutationPayload, documentFileName: string): SymbolLookupRequest | undefined {
  const traits = traitsOf(payload.action);
  if (traits.action === 'ReplaceFile') return undefined;
  if (analyzeFileLevelConsistency(payload, documentFileName).isFileLevel) return undefined;
  const targetSymbol = payload.targetSymbol?.trim();
  if (!targetSymbol) return undefined;
  return {
    targetSymbol,
    anchor: payload.anchor?.trim(),
    // A whole-symbol delete passes empty code, which pickSymbol reads as "decide by the anchor's declaration line"
    fullSymbolReplacement: traits.isWholeSymbol && !traits.isInsert
      ? (traits.isDelete ? '' : payload.expectedReplacement ?? undefined)
      : undefined
  };
}

/**
 * The range a change replaces, deletes or inserts before. `symbolResult` is the outcome of the lookup symbolLookupFor
 * asked for (required when it asked for one). Throws when the target cannot be located safely; weaker matches the user
 * should check come back in `warnings`.
 */
export function resolveTargetRange(
  document: TextSnapshot,
  payload: LocateMutationPayload,
  options?: AnchorSearchOptions,
  symbolResult?: SymbolResolutionResult
): TargetRangeResolution {
  const strict = Boolean(options?.strict);
  const traits = traitsOf(payload.action);
  const isFullSymbol = traits.isWholeSymbol;
  const warnings: string[] = [];
  if (traits.action === 'ReplaceFile') {
    return {
      range: computeFullDocumentRange(document),
      source: 'AST',
      isDegradedSignatureOnly: false,
      reason: 'Full file replacement target (ReplaceFile).'
    };
  }

  const isDelete = traits.isDelete;
  const isNew = traits.isInsert;
  const anchor = payload.anchor?.trim();

  const analysis = analyzeFileLevelConsistency(payload, document.fileName);
  const isFileLevel = analysis.isFileLevel;
  const effectiveTargetSymbol = isFileLevel ? undefined : payload.targetSymbol?.trim();

  let scopeRange: Range | undefined;
  let resolutionSource: ResolutionSource = 'NONE';
  let isDegradedSignatureOnly = false;
  let symbolKind: SymbolKind | undefined;
  let documentSymbol: SymbolNode | undefined;
  let resolvedTargetSymbol: string | undefined;
  let preserveMembers: boolean | undefined;
  let boundsGuessed = false;

  if (!analysis.warning && payload.targetSymbol && isFileLevel) {
    logger.info(
      'anchorMatcher',
      `Target '${payload.targetSymbol}' identified as file-level target for '${document.fileName}'. Bypassing AST symbol lookup.`
    );
  }

  // 1. Resolve symbol boundaries via AST or fallback
  if (effectiveTargetSymbol) {
    if (!symbolResult) {
      throw new Error(`Internal error: no symbol lookup result for '${effectiveTargetSymbol}' (see symbolLookupFor).`);
    }
    const symbolRes: SymbolResolutionResult = symbolResult;

    // An insertion whose target the language server confirms does not exist yet (the symbol being created) is located
    // by its anchor alone, file-wide; nothing is replaced and an ambiguous anchor is still refused below.
    const knownSymbols = symbolRes.symbolsWithoutTarget;
    const insertsAbsentSymbol = isNew && Boolean(anchor) && knownSymbols !== undefined;
    // A Replace/Delete naming a symbol that does not exist (e.g. a rename's new name) is resolved through its anchor when
    // that verbatim line uniquely sits in an existing declaration's header: the anchor names what is edited.
    const declaredAtAnchor = !isNew && anchor && knownSymbols
      ? findDeclarationAtAnchor(document, anchor, knownSymbols)
      : undefined;
    if (insertsAbsentSymbol) {
      logger.info('anchorMatcher', `'${effectiveTargetSymbol}' is not in the AST yet; locating InsertBefore by anchor file-wide.`);
      const soleType = isClosingBraceAnchor(anchor!) ? findSoleTopLevelType(knownSymbols!) : undefined;
      if (soleType) {
        scopeRange = soleType.range;
        resolutionSource = 'AST';
        symbolKind = soleType.kind;
        documentSymbol = soleType;
      }
    } else if (declaredAtAnchor) {
      logger.info('anchorMatcher', `'${effectiveTargetSymbol}' is not in the AST; the anchor names the existing declaration '${declaredAtAnchor.name}'.`);
      scopeRange = declaredAtAnchor.range;
      resolutionSource = 'AST';
      symbolKind = declaredAtAnchor.kind;
      documentSymbol = declaredAtAnchor;
      resolvedTargetSymbol = declaredAtAnchor.name;
    } else if (!symbolRes.range) {
      if (strict) {
        const errMsg = `Target symbol '${effectiveTargetSymbol}' could not be resolved in AST (${symbolRes.reason}).`;
        logger.error('anchorMatcher', `[Strict Direct Apply] ${errMsg}`);
        throw new Error(errMsg);
      }

      // Manual Flow Ultimate Safety Net: If symbol lookup failed completely, try locating the anchor directly
      if (anchor) {
        const directAnchor = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1);
        if (directAnchor) {
          const warnMsg = `Symbol '${effectiveTargetSymbol}' could not be resolved in AST; located approximate anchor at L${directAnchor.startPos.line + 1}. Verify selection before pasting.`;
          logger.warn('anchorMatcher', warnMsg);
          warnings.push(`Contrepoint: ${warnMsg}`);
          return {
            range: new Range(directAnchor.startPos, directAnchor.endPos),
            source: 'SIGNATURE_ONLY',
            isDegradedSignatureOnly: isFullSymbol,
            reason: `Symbol lookup failed; recovered via direct anchor match at L${directAnchor.startPos.line + 1}.`,
            warnings
          };
        }
      }

      const errMsg = `Target symbol '${effectiveTargetSymbol}' could not be resolved. Reason: ${symbolRes.reason}`;
      logger.error('anchorMatcher', errMsg);
      throw new Error(errMsg);
    }

    if (!insertsAbsentSymbol && !declaredAtAnchor) {
      if (strict && !TRUSTED_SOURCES.has(symbolRes.source)) {
        const errMsg = `Cannot direct-apply to '${effectiveTargetSymbol}': no language-server range (${symbolRes.astFailureReason ?? 'Language Server AST is unavailable'}); only a ${symbolRes.source} match was found. Use Arm & Locate instead.`;
        logger.error('anchorMatcher', `[Strict Direct Apply] ${errMsg}`);
        throw new Error(errMsg);
      }

      scopeRange = symbolRes.range;
      resolutionSource = symbolRes.source;
      isDegradedSignatureOnly = symbolRes.isDegradedSignatureOnly;
      symbolKind = symbolRes.symbolKind;
      documentSymbol = symbolRes.documentSymbol;
      preserveMembers = symbolRes.preserveMembers;
      boundsGuessed = Boolean(symbolRes.boundsGuessed);
      if (symbolRes.boundsGuessed && symbolRes.range) {
        const warnMsg = `'${effectiveTargetSymbol}' has unbalanced braces, so where it ends (L${symbolRes.range.end.line + 1}) is a guess. Check the selection before pasting.`;
        logger.warn('anchorMatcher', warnMsg);
        warnings.push(`Contrepoint: ${warnMsg}`);
      }
      if (symbolRes.anchorInOtherSymbol) {
        const warnMsg = `The change's anchor is in '${symbolRes.anchorInOtherSymbol}', but it names '${effectiveTargetSymbol}'; located '${effectiveTargetSymbol}' by its name. Check the selection, or fix the plan.`;
        logger.warn('anchorMatcher', warnMsg);
        warnings.push(`Contrepoint: ${warnMsg}`);
      }
    }
  }

  // 2. Full Symbol Mode: Always trust the Language Server's AST range, starting at column 0
  if (scopeRange && (isFullSymbol || (isDelete && !anchor))) {
    const fullSymbolRange = new Range(new Position(scopeRange.start.line, 0), scopeRange.end);
    return {
      range: fullSymbolRange,
      source: resolutionSource,
      isDegradedSignatureOnly,
      reason: `Selected symbol '${effectiveTargetSymbol}' via ${resolutionSource}`,
      symbolContainerRange: fullSymbolRange,
      symbolKind,
      documentSymbol,
      resolvedTargetSymbol,
      preserveMembers,
      ...(warnings.length > 0 ? { warnings } : {})
    };
  }

  if (!anchor) {
    if (strict && !isFullSymbol && !isNew) {
      throw new Error(
        `Surgical '${payload.action}' mutation on '${effectiveTargetSymbol ?? payload.filePath}' has no search anchor. Refusing to overwrite full symbol scope.`
      );
    }

    const fallbackScope = scopeRange
      ? new Range(new Position(scopeRange.start.line, 0), scopeRange.end)
      : undefined;
    return {
      range: fallbackScope,
      source: resolutionSource,
      isDegradedSignatureOnly,
      reason: scopeRange ? 'No anchor provided; using symbol scope.' : 'No anchor or targetSymbol provided.',
      symbolContainerRange: fallbackScope,
      symbolKind,
      documentSymbol,
      ...(warnings.length > 0 ? { warnings } : {})
    };
  }

  // If scopeRange is a 1-line degraded signature, search from that signature line to EOF. Otherwise the search also
  // covers the symbol's doc comment: a block edit may target it (a type's remarks a change makes stale), and some
  // language servers leave it outside the symbol's range (Roslyn starts at the attributes), as a whole-symbol replace
  // already allows for. Only doc comments directly above are taken, never an ordinary comment or other code.
  const startLine = scopeRange
    ? (isDegradedSignatureOnly ? scopeRange.start.line : startIncludingDocComment((line) => document.lineAt(line).text, scopeRange.start.line))
    : 0;
  const endLine =
    scopeRange && !isDegradedSignatureOnly ? scopeRange.end.line : document.lineCount - 1;

  // 3. Find normalized anchor inside scope. An insertion anchored on a type's lone closing brace means the type's own
  // brace, never the first inner one (the first member's end). The type is known from the language server, or, without
  // one, from balanced braces (its range then ends on its own brace) whose declaration line says it is a type.
  const isType = (resolutionSource === 'AST' && isTypeSymbol(symbolKind))
    || (resolutionSource === 'BRACE_HEURISTIC' && !boundsGuessed && scopeRange !== undefined
      && declaresType(document, scopeRange, effectiveTargetSymbol));
  let anchorSpan = isNew && scopeRange && isType && isClosingBraceAnchor(anchor)
    ? closingBraceSpan(document, scopeRange)
    : findNormalizedAnchorRange(document, anchor, startLine, endLine, { strict });

  // 4. The anchor is the verbatim text the edit replaces. When all of it matches exactly once in the file and that match
  // overlaps the symbol but runs past it (e.g. two adjacent fields named by the first), it is taken whole, as the markup
  // locator does for a comment above a tag: cutting it to the symbol would leave the rest behind next to the new code.
  if (scopeRange && !isNew && !isDegradedSignatureOnly && (!anchorSpan || anchorSpan.isPartialFallback)) {
    const whole = exactAnchorOverlapping(document, anchor, startLine, endLine);
    if (whole) {
      anchorSpan = whole;
      const warnMsg = `The anchor runs past '${effectiveTargetSymbol}' (L${startLine + 1}-L${endLine + 1}); selected all of it (L${whole.startPos.line + 1}-L${whole.endPos.line + 1}).`;
      logger.warn('anchorMatcher', warnMsg);
      warnings.push(`Contrepoint: ${warnMsg}`);
    }
  }

  if (!anchorSpan && effectiveTargetSymbol) {
    // In manual mode, if degraded signature picked the wrong overload, allow global fallback
    if (!strict && isDegradedSignatureOnly) {
      const globalFallback = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict: false });
      if (globalFallback) {
        anchorSpan = globalFallback;
      }
    }

    // An insertion removes nothing, so an anchor found outside the named symbol (e.g. the file's namespace line for new
    // usings) is still a safe insertion point; it is then file-level, not inside the symbol. Ambiguity is refused below.
    if (!anchorSpan && isNew) {
      anchorSpan = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict });
      if (anchorSpan) {
        logger.info('anchorMatcher', `InsertBefore anchor lies outside '${effectiveTargetSymbol}'; inserting at file level (L${anchorSpan.startPos.line + 1}).`);
        scopeRange = undefined;
        symbolKind = undefined;
        documentSymbol = undefined;
      }
    }

    if (!anchorSpan) {
      throw new Error(
        `Surgical anchor not found inside target symbol '${effectiveTargetSymbol}' (lines ${startLine + 1}-${endLine + 1}).`
      );
    }
  }

  if (!anchorSpan && !effectiveTargetSymbol) {
    anchorSpan = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict });
  }

  if (!anchorSpan) {
    if (strict) {
      throw new Error(
        `Surgical anchor could not be located in '${effectiveTargetSymbol ?? path.basename(document.fileName)}'.`
      );
    }

    const fallbackRange = scopeRange
      ? new Range(new Position(scopeRange.start.line, 0), scopeRange.end)
      : undefined;
    if (fallbackRange) {
      warnings.push(
        `Contrepoint: Anchor not found inside '${effectiveTargetSymbol ?? path.basename(document.fileName)}'; selected enclosing scope. Please verify before pasting.`
      );
    }
    return {
      range: fallbackRange,
      source: resolutionSource,
      isDegradedSignatureOnly,
      reason: 'Anchor match failed; fell back to scopeRange.',
      symbolContainerRange: fallbackRange,
      symbolKind,
      documentSymbol,
      warnings
    };
  }

  if (strict && (anchorSpan.matchCount ?? 1) > 1) {
    throw new Error(
      `Ambiguous surgical anchor: matched ${anchorSpan.matchCount} locations inside '${effectiveTargetSymbol ?? path.basename(document.fileName)}'. Use Arm & Locate to verify manually.`
    );
  }

  // Arm & Locate takes the first match where direct apply refuses: the user sees the selection, so they are told to check it.
  if (!strict && (anchorSpan.matchCount ?? 1) > 1) {
    warnings.push(
      `Contrepoint: Anchor matches ${anchorSpan.matchCount} places inside '${effectiveTargetSymbol ?? path.basename(document.fileName)}'; selected the first, at Line ${anchorSpan.startPos.line + 1}. Please verify selection before pasting.`
    );
  }

  if (!strict && anchorSpan.isPartialFallback) {
    warnings.push(
      `Contrepoint: Anchor matched partially at Line ${anchorSpan.startPos.line + 1}. Please verify selection before pasting.`
    );
  }

  const fullContainerRange = scopeRange
    ? new Range(
      new Position(Math.min(scopeRange.start.line, anchorSpan.startPos.line), 0),
      anchorSpan.endPos.line > scopeRange.end.line ? anchorSpan.endPos : scopeRange.end)
    : undefined;

  return {
    range: new Range(anchorSpan.startPos, anchorSpan.endPos),
    source: resolutionSource !== 'NONE' ? resolutionSource : 'AST',
    isDegradedSignatureOnly: false,
    reason: anchorSpan.isPartialFallback ? 'Anchor matched via partial line fallback.' : 'Anchor matched successfully.',
    symbolContainerRange: fullContainerRange,
    symbolKind,
    documentSymbol,
    resolvedTargetSymbol,
    warnings
  };
}

/**
 * The anchor's one exact match in the file (every line, whitespace-normalized; no token or partial fallback), when it
 * overlaps lines startLine-endLine; undefined when there is none, several, or it lies elsewhere.
 */
function exactAnchorOverlapping(document: TextSnapshot, anchor: string, startLine: number, endLine: number): MatchSpan | undefined {
  const span = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict: true, exactOnly: true });
  if (!span || (span.matchCount ?? 1) !== 1) return undefined;
  if (span.startPos.line > endLine || span.endPos.line < startLine) return undefined;
  return { startPos: span.startPos, endPos: span.endPos, isPartialFallback: false, matchCount: 1 };
}

function isTypeSymbol(kind: SymbolKind | undefined): boolean {
  return kind !== undefined && isTypeSymbolKind(kind);
}

/**
 * An InsertBefore anchor consisting only of a closing brace on a type can only mean "before the type's own closing
 * brace" (append a member); matching it against inner member braces is always wrong.
 */
/**
 * True when the first lines of a brace-matched range declare `name` as a type (class, interface, struct, enum, record,
 * trait, object, namespace, module or impl): what a language server's symbol kind would say, read from the code.
 */
function declaresType(document: TextSnapshot, range: Range, name: string | undefined): boolean {
  if (!name) return false;
  const escaped = name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const declaration = new RegExp(`\\b(class|interface|struct|enum|record|trait|object|namespace|module|impl)\\s+${escaped}\\b`);
  const last = Math.min(range.end.line, range.start.line + 3);
  for (let line = range.start.line; line <= last; line++) {
    if (declaration.test(document.lineAt(line).text)) return true;
  }
  return false;
}

function isClosingBraceAnchor(anchor: string): boolean {
  const trimmed = anchor.trim();
  return trimmed === '}' || trimmed === '};';
}

/**
 * The innermost declaration whose header (its doc comment, then the start of its range through its name) contains the
 * anchor's unique match. INVARIANT: the doc comment counts: Roslyn starts a member's range below it, and an anchor
 * copied from the file starts above it (a rename's declaration was refused when its anchor began at '/// <summary>').
 */
function findDeclarationAtAnchor(document: TextSnapshot, anchor: string, symbols: SymbolNode[]): SymbolNode | undefined {
  const span = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict: true });
  if (!span || (span.matchCount ?? 1) > 1) return undefined;

  const line = span.startPos.line;
  const lineText = (at: number) => document.lineAt(at).text;
  let header: SymbolNode | undefined;
  const visit = (nodes: SymbolNode[] | undefined) => {
    for (const node of nodes ?? []) {
      if (startIncludingDocComment(lineText, node.range.start.line) <= line && line <= node.selectionRange.end.line) header = node;
      visit(node.children);
    }
  };
  visit(symbols);
  return header && isAstRangeHealthy(document, header.range, header.kind).healthy ? header : undefined;
}

/**
 * The file's only top-level type (types directly under namespaces count; nested types do not), or undefined when the
 * file declares none or several. A "}" anchor for a member that does not exist yet can only target that type.
 */
function findSoleTopLevelType(symbols: SymbolNode[]): SymbolNode | undefined {
  const types: SymbolNode[] = [];
  const collect = (nodes: SymbolNode[] | undefined) => {
    for (const node of nodes ?? []) {
      if (isTypeSymbol(node.kind)) types.push(node);
      else if (node.kind === SymbolKind.Namespace || node.kind === SymbolKind.Module) collect(node.children);
    }
  };
  collect(symbols);
  return types.length === 1 ? types[0] : undefined;
}

function closingBraceSpan(document: TextSnapshot, typeRange: Range): MatchSpan | null {
  const line = typeRange.end.line;
  const text = document.lineAt(line).text;
  const column = text.lastIndexOf('}', Math.max(0, typeRange.end.character - 1));
  if (column < 0) return null;
  return { startPos: new Position(line, column), endPos: new Position(line, column + 1), matchCount: 1 };
}
