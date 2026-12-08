import { Position, Range } from '../text';
import { SymbolKind, SymbolNode } from '../symbols';

// MARKUP: a whole markup element located structurally by tag depth (no language-server symbols); trusted like AST.
// ANCHOR: a partial edit in a file kind that never returns symbols, located by its anchor matching exactly once.
export type ResolutionSource = 'AST' | 'MARKUP' | 'ANCHOR' | 'BRACE_HEURISTIC' | 'SIGNATURE_ONLY' | 'NONE';

export interface SymbolResolutionResult {
  range?: Range;
  source: ResolutionSource;
  isDegradedSignatureOnly: boolean;
  reason: string;
  /** Why the language server could not supply the range, when a fallback source was used instead. */
  astFailureReason?: string;
  /**
   * BRACE_HEURISTIC only: the closing brace was never found, so the range ends where the next declaration (or the
   * parent's closing brace) starts. Arm & Locate still selects it, with a warning to check it before pasting.
   */
  boundsGuessed?: boolean;
  /** Set when the language server returned the document's symbols and the target is not among them (e.g. it is being created). */
  symbolsWithoutTarget?: SymbolNode[];
  /** The language server returned no symbols at all for the document on every attempt. */
  noDocumentSymbols?: boolean;
  symbolKind?: SymbolKind;
  documentSymbol?: SymbolNode;
  /**
   * The type was chosen although the anchor pointed at its same-name member (a constructor): the replacement is only
   * accepted if every other member of the type survives the edit.
   */
  preserveMembers?: boolean;
  /**
   * The plan's qualified name chose this symbol, but its anchor occurs once, inside a same-name member of another type
   * (that member's name, e.g. "StormEffect.Apply"). The name wins; the user is warned.
   */
  anchorInOtherSymbol?: string;
}

export interface TargetRangeResolution {
  range?: Range;
  source: ResolutionSource;
  isDegradedSignatureOnly: boolean;
  reason?: string;
  symbolContainerRange?: Range;
  symbolKind?: SymbolKind;
  documentSymbol?: SymbolNode;
  /** Set when the named target was absent and the anchor identified the existing declaration actually edited. */
  resolvedTargetSymbol?: string;
  /** See SymbolResolutionResult.preserveMembers. */
  preserveMembers?: boolean;
  /** Messages for the user about a weaker match (approximate anchor, enclosing scope); the editor shows them. */
  warnings?: string[];
}

/** What the language-server symbol lookup is asked for; the editor runs the lookup, the core decides with its result. */
export interface SymbolLookupRequest {
  targetSymbol: string;
  anchor?: string;
  /** The whole-symbol replacement ('' for a whole-symbol delete); undefined for partial edits. */
  fullSymbolReplacement?: string;
}

export interface AnchorSearchOptions {
  strict?: boolean;
  /** Only a line-by-line whitespace-normalized match of the whole anchor counts: no token or partial fallback. */
  exactOnly?: boolean;
}

export interface MatchSpan {
  startPos: Position;
  endPos: Position;
  isPartialFallback?: boolean;
  matchCount?: number;
}

export interface DeclarationMatch {
  line: number;
  candidateCount: number;
  disambiguatedBy: string;
  matchedSpan?: MatchSpan;
}
