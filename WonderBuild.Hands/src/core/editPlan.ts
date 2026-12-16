import { LocateMutationPayload } from '../ipc/types';
import { Position, Range, TextSnapshot } from './text';
import { SymbolKind, SymbolNode } from './symbols';
import { ActionTraits, traitsOf } from './mutationActions';
import { TargetRangeResolution } from './locator/types';
import { alignIndentation } from './indentationAligner';
import { assertNoDrift, hasBaseline } from './driftValidator';
import { BaselineComparison } from './baselineDiff';
import { declarationLineOffset, findOmittedPreamble, keptPreambleWarning, omittedPreambleReason, startIncludingDocComment } from './symbolPreamble';
import { PostEditVerificationResult, verifyPostEditIntegrity } from './astVerifier';

/**
 * Turns a located target into the exact edit: which text to replace and with what. Every editor plans with this and
 * then only presents (Arm & Locate) or applies (direct apply) the plan.
 */

/**
 * How the plan is used. The two flows differ in three rules that predate this module and are kept as they were:
 * - 'direct' refuses a degraded (signature-only) location; 'arm' accepts it and the editor warns the user.
 * - 'arm' leaves a whole-file replacement's conflict check to the editor (it compares the buffer with the file on disk).
 * - 'direct' writes nothing for a delete; 'arm' keeps the aligned replacement text as the change's expected text.
 */
export type PlanMode = 'arm' | 'direct';

export interface EditPlan {
  ok: true;
  traits: ActionTraits;
  resolution: TargetRangeResolution;
  /** The located code, conflict-checked: what Arm & Locate highlights before an insertion moves the caret. */
  locatedRange: Range;
  /** The span the edit replaces (empty for an insertion at the end of the file). */
  editRange: Range;
  /** The text that replaces editRange (aligned to the target's indentation). */
  text: string;
  /** The baseline for the file's next change: the sent baseline with this edit applied; undefined without a baseline. */
  nextBaselineText?: string;
  /** Messages for the user about how the edit was adjusted (Arm & Locate shows them). */
  warnings?: string[];
}

/** Why no edit can be planned; the editor shows `revealRange` (when set) so the user sees where it was aimed. */
export interface EditPlanRefusal {
  ok: false;
  stage: 'Locator' | 'Drift' | 'Validation';
  reason: string;
  revealRange?: Range;
}

export function planEdit(
  document: TextSnapshot,
  payload: LocateMutationPayload,
  resolution: TargetRangeResolution,
  mode: PlanMode
): EditPlan | EditPlanRefusal {
  const traits = traitsOf(payload.action);
  const targetRange = resolution.range;
  if (!targetRange) {
    return { ok: false, stage: 'Locator', reason: `Target '${payload.targetSymbol ?? payload.anchor}' not found.` };
  }
  if (mode === 'direct' && resolution.isDegradedSignatureOnly) {
    return {
      ok: false,
      stage: 'Locator',
      reason: `Cannot direct-apply '${payload.targetSymbol}': AST is degraded and symbol bounds could not be verified.`
    };
  }

  let locatedRange = editSpan(document, targetRange, traits);

  const skipDriftCheck = mode === 'arm' && traits.action === 'ReplaceFile';
  if (!skipDriftCheck) {
    try {
      assertNoDrift(document, locatedRange, payload);
    } catch (err: unknown) {
      return { ok: false, stage: 'Drift', reason: messageOf(err), revealRange: locatedRange };
    }
  }

  // A replacement without the symbol's attributes/doc comment would delete them. Direct apply refuses it (the model's
  // slip is reported, not worked around); Arm & Locate selects from the declaration down instead, so they stay, and warns.
  const warnings: string[] = [];
  const omitted = omittedPreamble(document, locatedRange, payload, traits);
  if (omitted) {
    const offset = mode === 'arm' ? declarationLineOffset(document.getText(locatedRange), payload.anchor ?? undefined) : undefined;
    if (offset === undefined) {
      return { ok: false, stage: 'Validation', reason: omittedPreambleReason(payload.targetSymbol ?? undefined, omitted), revealRange: locatedRange };
    }
    locatedRange = new Range(new Position(locatedRange.start.line + offset, 0), locatedRange.end);
    warnings.push(keptPreambleWarning(payload.targetSymbol ?? undefined, omitted));
  }

  const rawCode = mode === 'direct' && traits.isDelete ? '' : (payload.expectedReplacement ?? '');
  let editRange = locatedRange;
  let text: string;
  if (traits.action === 'ReplaceFile') {
    text = rawCode;
  } else if (traits.isInsert) {
    const insertPos = computeAdditionInsertPosition(
      document,
      locatedRange,
      Boolean(payload.anchor?.trim()),
      resolution.symbolKind,
      resolution.documentSymbol
    );
    const addition = buildAdditionLineReplacement(document, insertPos, rawCode);
    editRange = addition.range;
    text = addition.payload;
  } else {
    const anchorLine = locatedRange.start.line;
    const targetLineText = document.lineCount > 0 ? document.lineAt(anchorLine).text : '';
    const targetIndent = (targetLineText.match(/^[ \t]*/) ?? [''])[0];
    text = mode === 'direct' && traits.isDelete ? '' : alignIndentation(rawCode, targetIndent, false, document.languageId);
  }

  return {
    ok: true,
    traits,
    resolution,
    locatedRange,
    editRange,
    text,
    nextBaselineText: nextBaselineAfter(payload, document.getText(), editRange, traits.isDelete ? '' : text),
    ...(warnings.length > 0 ? { warnings } : {})
  };
}

/** A document's text and its language-server symbols at one moment (symbols undefined when the server gave none). */
export interface DocumentState {
  text: string;
  symbols: SymbolNode[] | undefined;
}

/**
 * Checks an applied plan: delimiter and markup balance, and that the edit removed no symbol besides its target. The
 * editor reverts the edit when this fails.
 */
export function verifyEdit(
  plan: EditPlan,
  payload: LocateMutationPayload,
  languageId: string,
  before: DocumentState,
  after: DocumentState
): PostEditVerificationResult {
  return verifyPostEditIntegrity({
    languageId,
    beforeText: before.text,
    afterText: after.text,
    beforeSymbols: before.symbols,
    afterSymbols: after.symbols,
    targetSymbol: plan.resolution.resolvedTargetSymbol ?? payload.targetSymbol,
    action: plan.traits.action,
    preserveTargetMembers: plan.resolution.preserveMembers
  });
}

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : String(err);
}

/**
 * The lines an edit covers: an insertion keeps the located range; any other edit starts at column 0 so existing leading
 * spaces are replaced; a whole-symbol action also owns the doc comment directly above the symbol.
 */
export function editSpan(document: TextSnapshot, targetRange: Range, traits: ActionTraits): Range {
  if (traits.isInsert) return new Range(targetRange.start, targetRange.end);
  const startLine = traits.isWholeSymbol
    ? startIncludingDocComment((line) => document.lineAt(line).text, targetRange.start.line)
    : targetRange.start.line;
  const span = new Range(new Position(startLine, 0), targetRange.end);
  return traits.isDelete ? wholeLineDeleteSpan(document, span) : span;
}

/**
 * A delete takes its lines whole, line breaks included, so no empty lines are left where the code was; when a blank line
 * separated it from both neighbours, one of the two goes with it. When code follows on its last line, the delete runs
 * from its first character up to that code, which takes its place and its indentation.
 */
export function wholeLineDeleteSpan(document: TextSnapshot, span: Range): Range {
  const rest = document.lineAt(span.end.line).text.slice(span.end.character);
  if (rest.trim()) {
    const start = new Position(span.start.line, document.lineAt(span.start.line).firstNonWhitespaceCharacterIndex);
    return new Range(start, new Position(span.end.line, span.end.character + rest.length - rest.trimStart().length));
  }
  const blank = (line: number) => line >= 0 && line < document.lineCount && document.lineAt(line).isEmptyOrWhitespace;

  let after = span.end.line + 1;
  if (blank(after) && (span.start.line === 0 || blank(span.start.line - 1))) after++;
  if (after < document.lineCount) return new Range(span.start, new Position(after, 0));

  // It runs to the end of the file: the line break before it goes instead
  const start = span.start.line > 0 ? document.lineAt(span.start.line - 1).range.end : span.start;
  return new Range(start, document.lineAt(document.lineCount - 1).range.end);
}

/**
 * A ReplaceSymbol overwrites the language server's span, attributes and doc comment included; a replacement that drops
 * them would delete them silently, so it is refused (the model must repeat them, changed or not).
 */
function omittedPreamble(document: TextSnapshot, span: Range, payload: LocateMutationPayload, traits: ActionTraits): string[] | undefined {
  if (traits.action !== 'ReplaceSymbol') return undefined;
  return findOmittedPreamble(document.getText(span), payload.anchor ?? undefined, payload.expectedReplacement ?? '');
}

/**
 * The baseline for the file's next change: the sent baseline with this edit applied, or (without one) undefined, so the
 * live text at completion is taken instead.
 */
export function nextBaselineAfter(
  payload: LocateMutationPayload, liveText: string, range: Range, replacement: string
): string | undefined {
  if (!hasBaseline(payload)) return undefined;
  return new BaselineComparison(payload.baselineText!, liveText).applyEdit(range.start, range.end, replacement);
}

const CONTAINER_SYMBOL_KINDS = new Set<SymbolKind>([
  SymbolKind.Class,
  SymbolKind.Interface,
  SymbolKind.Struct,
  SymbolKind.Namespace,
  SymbolKind.Module,
  SymbolKind.Package,
  SymbolKind.Enum
]);

/** Type containers: an anchor on their header puts new code before them. Namespaces and modules always take it inside. */
const TYPE_SYMBOL_KINDS = new Set<SymbolKind>([
  SymbolKind.Class,
  SymbolKind.Interface,
  SymbolKind.Struct,
  SymbolKind.Enum
]);

const ATTRIBUTE_OR_DOC_COMMENT_LINE = /^\s*(?:\[[^\]]+\]|@[A-Za-z_$][\w$.]*|\/\/\/|##)/;

/** Line whose indentation a new member of the container should copy: its last member, else the line above the closing delimiter. */
function memberIndentLine(container: SymbolNode, closingLine: number): number {
  const children = container.children ?? [];
  return children.length > 0
    ? children[children.length - 1].range.start.line
    : Math.max(container.range.start.line, closingLine - 1);
}

/** The nearest non-blank line above `line`, or `line` itself when there is none. */
function codeLineAbove(document: TextSnapshot, line: number): number {
  for (let above = line - 1; above >= 0; above--) {
    if (document.lineAt(above).text.trim().length > 0) return above;
  }
  return line;
}

function walkUpLeadingAttributesAndDocComments(
  document: TextSnapshot,
  startLine: number,
  minLine: number = 0
): number {
  let line = startLine;
  while (line > minLine) {
    const prevText = document.lineAt(line - 1).text;
    if (ATTRIBUTE_OR_DOC_COMMENT_LINE.test(prevText)) {
      line--;
    } else {
      break;
    }
  }
  return line;
}

export function computeAdditionInsertPosition(
  document: TextSnapshot,
  effectiveRange: Range,
  hasAnchor: boolean,
  symbolKind?: SymbolKind,
  documentSymbol?: SymbolNode
): { insertLine: number; indentLine: number; isAtOrPastEof: boolean } {
  const isContainer =
    (symbolKind !== undefined && CONTAINER_SYMBOL_KINDS.has(symbolKind)) ||
    Boolean(documentSymbol?.children && documentSymbol.children.length > 0);

  const containerDeclEndLine = documentSymbol?.selectionRange
    ? documentSymbol.selectionRange.end.line
    : effectiveRange.start.line;

  const anchoredOnContainerHeader =
    hasAnchor &&
    documentSymbol !== undefined &&
    effectiveRange.start.line <= containerDeclEndLine;

  // Tier 0: the anchor is a type's own declaration line. InsertBefore means before the anchor, which stays (the planner
  // contract): the new code goes before the type, above its attributes and doc comments. A new member of a type is
  // anchored on one of its members, and a type with no members is replaced. Never redirected inside: a later
  // ReplaceSymbol of the type would replace the inserted code away.
  const containerKind = documentSymbol?.kind ?? symbolKind;
  if (anchoredOnContainerHeader && containerKind !== undefined && TYPE_SYMBOL_KINDS.has(containerKind)) {
    const headerLine = Math.min(documentSymbol!.range.start.line, effectiveRange.start.line);
    return {
      insertLine: walkUpLeadingAttributesAndDocComments(document, headerLine),
      indentLine: headerLine,
      isAtOrPastEof: false
    };
  }

  // Tier 1: Container-level addition (no anchor, or anchored on a namespace/module header): the new code becomes the
  // container's first member
  if (isContainer && (!hasAnchor || anchoredOnContainerHeader)) {
    if (documentSymbol?.children && documentSymbol.children.length > 0) {
      const firstChild = documentSymbol.children[0];
      const minMemberLine = Math.min(document.lineCount - 1, containerDeclEndLine + 1);
      const firstMemberLine = walkUpLeadingAttributesAndDocComments(
        document,
        firstChild.range.start.line,
        minMemberLine
      );
      return {
        insertLine: firstMemberLine,
        indentLine: firstChild.range.start.line,
        isAtOrPastEof: false
      };
    }

    if (!hasAnchor && effectiveRange.end.line > effectiveRange.start.line) {
      const endLineText = document.lineAt(effectiveRange.end.line).text.trim();
      if (endLineText.startsWith('}')) {
        return {
          insertLine: effectiveRange.end.line,
          indentLine: Math.max(effectiveRange.start.line, effectiveRange.end.line - 1),
          isAtOrPastEof: false
        };
      }
    }
  }

  // Tier 2: InsertBefore an inner member, statement, XAML tag, or .tscn node
  if (hasAnchor) {
    let targetStartLine = effectiveRange.start.line;
    if (documentSymbol?.children && documentSymbol.children.length > 0) {
      const matchingChild = documentSymbol.children.find(
        (c) =>
          c.selectionRange.start.line === effectiveRange.start.line ||
          (c.range.start.line <= effectiveRange.start.line &&
            effectiveRange.start.line <= c.selectionRange.end.line)
      );
      if (matchingChild) {
        targetStartLine = Math.min(targetStartLine, matchingChild.range.start.line);
      }
    }

    const minInnerLine = documentSymbol ? containerDeclEndLine + 1 : 0;
    const insertLine = walkUpLeadingAttributesAndDocComments(
      document,
      targetStartLine,
      Math.min(targetStartLine, minInnerLine)
    );
    // Before the container's own closing delimiter the new code is a member, so it takes member indentation.
    const closesContainer = isContainer && documentSymbol !== undefined && effectiveRange.start.line === documentSymbol.range.end.line;
    // Without a symbol (no language server), code put before a lone closing brace goes inside its block: it takes the
    // indentation of the nearest code above, the block's last member or statement, not the brace's own.
    const beforeLoneBrace = documentSymbol === undefined && /^\s*\};?\s*$/.test(document.lineAt(effectiveRange.start.line).text);
    return {
      insertLine,
      indentLine: closesContainer
        ? memberIndentLine(documentSymbol!, effectiveRange.start.line)
        : beforeLoneBrace ? codeLineAbove(document, effectiveRange.start.line) : effectiveRange.start.line,
      isAtOrPastEof: false
    };
  }

  const nextLine = effectiveRange.end.line + 1;
  return {
    insertLine: nextLine,
    indentLine: effectiveRange.start.line,
    isAtOrPastEof: nextLine >= document.lineCount
  };
}

export function buildAdditionLineReplacement(
  document: TextSnapshot,
  insertPos: { insertLine: number; indentLine: number; isAtOrPastEof: boolean },
  rawCode: string
): { range: Range; payload: string } {
  const { insertLine, indentLine, isAtOrPastEof } = insertPos;

  if (isAtOrPastEof || document.lineCount === 0) {
    const targetLineText = document.lineCount > 0 ? document.lineAt(Math.min(indentLine, document.lineCount - 1)).text : '';
    const match = targetLineText.match(/^[ \t]*/);
    const targetIndent = match ? match[0] : '';
    let aligned = alignIndentation(rawCode, targetIndent, false, document.languageId);
    if (!aligned.startsWith('\n')) {
      aligned = `\n${aligned}`;
    }
    const caret = document.lineCount > 0
      ? document.lineAt(document.lineCount - 1).range.end
      : new Position(0, 0);
    return {
      range: new Range(caret, caret),
      payload: aligned
    };
  }

  const existingLine = document.lineAt(insertLine).text;
  const indentLineText = document.lineAt(indentLine).text;
  const match = indentLineText.match(/^[ \t]*/);
  let targetIndent = match ? match[0] : '';

  const trimmedExisting = existingLine.trim();
  const isClosingMarkupTag = trimmedExisting.startsWith('</');
  if (isClosingMarkupTag && indentLine === insertLine) {
    targetIndent = `${targetIndent}    `;
  }

  const alignedNewCode = alignIndentation(rawCode, targetIndent, false, document.languageId);
  const isMarkupLine = trimmedExisting.startsWith('<');
  const separator = alignedNewCode.includes('\n') && !isMarkupLine ? '\n\n' : '\n';
  const payload = `${alignedNewCode}${separator}${existingLine}`;

  const range = new Range(
    new Position(insertLine, 0),
    new Position(insertLine, existingLine.length)
  );

  return { range, payload };
}
