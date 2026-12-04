import { Position, Range, TextSnapshot } from '../text';
import { logger } from '../logger';
import { SymbolLookupRequest, SymbolResolutionResult } from './types';
import { findUniqueAnchorLines } from './normalizedTextScanner';
import { resolveDeclarationLine } from './signatureDisambiguator';
import { BRACE_LANGUAGES, scanBalancedBlock } from './braceScanner';
import { isMarkupDocument, locateMarkupElement } from './markupLocator';

export interface SymbolFallbackOptions {
  /** The editor's language server has returned symbols for this file kind before (so none now means "not ready"). */
  symbolProviderKnown: boolean;
}

/**
 * Locates a symbol given the language server's answer (astResult): that range when it has one, else, in order, a
 * markup element by tag depth, a unique anchor in a file kind without symbols, a balanced brace block from the
 * declaration line, or the declaration line itself (flagged as degraded).
 */
export function locateSymbolRange(
  document: TextSnapshot,
  request: SymbolLookupRequest,
  astResult: SymbolResolutionResult,
  options: SymbolFallbackOptions
): SymbolResolutionResult {
  const { targetSymbol, anchor, fullSymbolReplacement } = request;

  if (astResult.range) {
    return astResult;
  }

  logger.warn('symbolLocator', `LSP AST failed for '${targetSymbol}': ${astResult.reason}`);

  // Markup has no language-server symbols in most setups; a whole element is still located structurally.
  if (isMarkupDocument(document)) {
    const markup = locateMarkupElement(document, targetSymbol, anchor, fullSymbolReplacement);
    if (markup.range) {
      logger.info('symbolLocator', markup.reason);
      return { range: markup.range, source: 'MARKUP', isDegradedSignatureOnly: false, reason: markup.reason, astFailureReason: astResult.reason };
    }
    logger.warn('symbolLocator', `Markup element lookup failed for '${targetSymbol}': ${markup.reason}`);
  }

  const anchored = locateBySymbolFreeAnchor(document, astResult, options.symbolProviderKnown, anchor, fullSymbolReplacement);
  if (anchored) {
    logger.info('symbolLocator', anchored.reason);
    return anchored;
  }

  // 2. Locate exact declaration line (overload & multi-class aware)
  const declMatch = resolveDeclarationLine(document, targetSymbol, anchor);
  if (!declMatch) {
    return {
      source: 'NONE',
      isDegradedSignatureOnly: false,
      reason: `Failed to locate '${targetSymbol}' via AST or normalized signature scan.`,
      symbolsWithoutTarget: astResult.symbolsWithoutTarget
    };
  }

  // 3. Brace balancing from the declaration line (C-family languages). Direct apply never trusts it (anchorMatcher's
  // TRUSTED_SOURCES); Arm & Locate selects it, and warns when its end is a guess (boundsGuessed).
  // INVARIANT: not from a matched anchor span: that line is the anchor, not a declaration, and its span is kept below.
  if (!declMatch.matchedSpan && BRACE_LANGUAGES.has(document.languageId)) {
    try {
      const braceRes = scanBalancedBlock(document, declMatch.line);
      if (braceRes.range) {
        logger.info('symbolLocator', `Brace heuristic SUCCEEDED: ${braceRes.reason}`);
        return { ...braceRes, astFailureReason: astResult.reason, symbolsWithoutTarget: astResult.symbolsWithoutTarget };
      }
    } catch (err) {
      logger.error('symbolLocator', `Brace heuristic error: ${err}`);
    }
  }

  // 4. Safe Fallback: Select disambiguated signature line or preserved anchor span and warn user
  const sigRange = declMatch.matchedSpan
    ? new Range(declMatch.matchedSpan.startPos, declMatch.matchedSpan.endPos)
    : new Range(
        new Position(declMatch.line, 0),
        document.lineAt(declMatch.line).range.end
      );

  const ambiguityInfo =
    declMatch.candidateCount > 1
      ? ` (${declMatch.candidateCount} candidates found; disambiguated via ${declMatch.disambiguatedBy})`
      : '';

  const reason = declMatch.matchedSpan
    ? `LSP unavailable (${astResult.reason}). Matched full anchor span from L${declMatch.matchedSpan.startPos.line + 1} to L${declMatch.matchedSpan.endPos.line + 1}.`
    : `LSP unavailable (${astResult.reason}). Selected signature at L${declMatch.line + 1}${ambiguityInfo}.`;

  logger.warn('symbolLocator', reason);

  return {
    range: sigRange,
    source: 'SIGNATURE_ONLY',
    isDegradedSignatureOnly: !declMatch.matchedSpan,
    reason,
    astFailureReason: astResult.reason,
    symbolsWithoutTarget: astResult.symbolsWithoutTarget
  };
}

/**
 * A file kind that has never returned symbols this session (e.g. scene, config or data files) has no symbol scope to
 * honor: a partial edit is located by its anchor when that matches exactly once. Whole-symbol replacements and kinds
 * whose language server merely is not ready never take this path.
 */
function locateBySymbolFreeAnchor(
  document: TextSnapshot,
  astResult: SymbolResolutionResult,
  symbolProviderKnown: boolean,
  anchor?: string,
  fullSymbolReplacement?: string
): SymbolResolutionResult | undefined {
  if (!astResult.noDocumentSymbols || fullSymbolReplacement !== undefined || symbolProviderKnown) {
    return undefined;
  }
  const span = findUniqueAnchorLines(document, anchor);
  if (!span) return undefined;

  return {
    range: new Range(span.start, 0, span.end, document.lineAt(span.end).text.length),
    source: 'ANCHOR',
    isDegradedSignatureOnly: false,
    reason: `No symbols for this file kind; located by its unique anchor (L${span.start + 1}-L${span.end + 1}).`,
    astFailureReason: astResult.reason
  };
}
