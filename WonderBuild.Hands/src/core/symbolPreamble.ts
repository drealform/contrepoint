/**
 * A whole-symbol replace covers the language server's span of the symbol, which starts at its attributes, decorators or
 * doc comment (its "preamble"), above the declaration line the plan's anchor names. The replacement must therefore carry
 * that preamble too, changed or not. This check catches a replacement that silently drops it, without per-language
 * rules: the preamble is simply whatever the span holds above the declaration line.
 */

/**
 * Language servers disagree on whether a symbol's range covers its doc comment (Roslyn treats it as trivia and starts
 * at the attributes). A whole-symbol action owns its doc comment, so the span is extended up over the doc comments
 * directly above it: '///' lines and whole '/** ... *&#47;' blocks. An ordinary '/* ... *&#47;' block, a '//' or '#'
 * comment, a blank or any other line stops the extension, so a comment is never taken in part.
 */
export function startIncludingDocComment(lineAt: (line: number) => string, spanStartLine: number): number {
  let start = spanStartLine;
  while (start > 0) {
    const above = lineAt(start - 1).trim();
    if (above.startsWith('///')) {
      start--;
      continue;
    }

    if (!above.endsWith('*/')) break;
    const opener = blockCommentOpener(lineAt, start - 1);
    if (opener === undefined || !lineAt(opener).trim().startsWith('/**')) break;
    start = opener;
  }
  return start;
}

/** The line that opens the block comment ending on closingLine, or undefined when it cannot be told for sure. */
function blockCommentOpener(lineAt: (line: number) => string, closingLine: number): number | undefined {
  for (let line = closingLine; line >= 0; line--) {
    const text = lineAt(line).trim();
    if (text.startsWith('/*')) return line;
    if (line < closingLine && text.includes('*/')) return undefined;
  }
  return undefined;
}

function normalize(line: string): string {
  return line.trim().replace(/\s+/g, ' ');
}

function firstNonBlankLine(text: string | undefined): string | undefined {
  return text?.split(/\r?\n/).map(normalize).find((line) => line.length > 0);
}

/**
 * Returns the original preamble lines the replacement omits entirely, or undefined when there is nothing to refuse:
 * no preamble, no locatable declaration line, or a replacement that keeps (or rewrites) its preamble.
 */
export function findOmittedPreamble(originalSpan: string, anchor: string | undefined, replacement: string): string[] | undefined {
  const declaration = firstNonBlankLine(anchor);
  if (!declaration) return undefined;

  const originalLines = originalSpan.split(/\r?\n/).map(normalize);
  const declarationIndex = originalLines.findIndex((line) => line.includes(declaration));
  if (declarationIndex <= 0) return undefined;

  const preamble = originalLines.slice(0, declarationIndex).filter((line) => line.length > 0);
  if (preamble.length === 0) return undefined;

  const replacementLines = replacement.split(/\r?\n/).map(normalize).filter((line) => line.length > 0);
  if (preamble.some((line) => replacementLines.includes(line))) return undefined;

  // A replacement that writes its own preamble (new attributes or doc text) before the declaration is a deliberate change.
  const replacementDeclaration = replacementLines.findIndex((line) => line.includes(declaration));
  if (replacementDeclaration > 0) return undefined;

  return preamble;
}

/**
 * The line of originalSpan (counted from its first line) holding the declaration the anchor names; undefined when it is
 * not found or is the span's first line. Arm & Locate starts its selection there when the replacement omits the whole
 * preamble, so the preamble stays as it is instead of being overwritten.
 */
export function declarationLineOffset(originalSpan: string, anchor: string | undefined): number | undefined {
  const declaration = firstNonBlankLine(anchor);
  if (!declaration) return undefined;
  const index = originalSpan.split(/\r?\n/).map(normalize).findIndex((line) => line.includes(declaration));
  return index > 0 ? index : undefined;
}

/** Arm & Locate's warning when it keeps an omitted preamble by selecting from the declaration down. */
export function keptPreambleWarning(symbol: string | undefined, omitted: string[]): string {
  const shown = omitted.slice(0, 3).join(' ');
  const more = omitted.length > 3 ? ` (+${omitted.length - 3} more)` : '';
  return `Contrepoint: the replacement for '${symbol ?? 'symbol'}' starts at its declaration and leaves out its ` +
    `attributes/doc comment (${shown}${more}). The selection starts at the declaration, so they stay unchanged.`;
}

/** The refusal reason for an omitted preamble, short enough for a status line. */
export function omittedPreambleReason(symbol: string | undefined, omitted: string[]): string {
  const shown = omitted.slice(0, 3).join(' ');
  const more = omitted.length > 3 ? ` (+${omitted.length - 3} more)` : '';
  return `Refused: the replacement for '${symbol ?? 'symbol'}' omits its attributes/doc comment (${shown}${more}). ` +
    'A whole-symbol replace must repeat them, changed or not.';
}
