import { Position, Range, TextSnapshot } from '../text';
import { findUniqueAnchorLines } from './normalizedTextScanner';

/**
 * Locates whole elements in markup files that have no language-server symbols. No element tree is built: the element
 * starts at the replacement's own opening tag (or the nearest same-name tag above a unique anchor) and ends where the
 * nesting depth of that one tag name returns to zero.
 */
export const MARKUP_LANGUAGES = new Set(['xml', 'xaml', 'axaml', 'html', 'svg']);

// HTML void elements never close; they are left out of the balance so adding a <br> is not an unclosed tag.
const VOID_ELEMENTS = new Set(['area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'source', 'track', 'wbr']);
const TAG_NAME = '[A-Za-z_][\\w.:-]*';
const ATTRIBUTES = `(?:[^>"']|"[^"]*"|'[^']*')*?`;
const ANY_TAG = new RegExp(`<(/)?(${TAG_NAME})${ATTRIBUTES}(/)?>`, 'g');
const COMMENT = /<!--[\s\S]*?-->/g;
const blankComments = (text: string) => text.replace(COMMENT, (c) => ' '.repeat(c.length));

export function isMarkupDocument(document: TextSnapshot): boolean {
  return MARKUP_LANGUAGES.has(document.languageId);
}

export function locateMarkupElement(
  document: TextSnapshot,
  targetSymbol: string,
  anchor?: string,
  replacement?: string
): { range?: Range; reason: string } {
  const openingLine = replacement?.split('\n').map((l) => l.trim()).find((l) => l.length > 0);
  const tagName = tagNameOf(openingLine) ?? tagNameOf(`<${targetSymbol.trim()}`);
  const anchorSpan = findUniqueAnchorLines(document, anchor);

  const startLine = tagName ? findLineByOpeningTag(document, openingLine) ?? findStartFromAnchor(document, tagName, anchorSpan) : undefined;
  const end = tagName && startLine !== undefined ? findElementEnd(document, startLine, tagName) : undefined;
  if (startLine === undefined || !end) {
    // Partial edits (no whole-element replacement) often name the target by x:Name, x:Class or a binding rather than a
    // tag; their verbatim anchor alone locates them when it matches once. The tag-balance check guards the result.
    if (replacement === undefined && anchorSpan) {
      return {
        range: new Range(anchorSpan.start, 0, anchorSpan.end, document.lineAt(anchorSpan.end).text.length),
        reason: `Resolved '${targetSymbol}' by its unique anchor (L${anchorSpan.start + 1}-L${anchorSpan.end + 1})`
      };
    }
    if (!tagName) return { reason: `'${targetSymbol}' does not name a markup element and the anchor does not match once.` };
    return startLine === undefined
      ? { reason: `No unique <${tagName}> start: the replacement's opening tag and the anchor do not single one out.` }
      : { reason: `<${tagName}> at L${startLine + 1} has no matching closing tag.` };
  }

  // The anchor is verbatim text the edit replaces, so the scope must hold all of it (e.g. a comment just above the tag).
  let [first, last, lastChar] = [startLine, end.line, end.character];
  if (anchorSpan && anchorSpan.start <= end.line && anchorSpan.end >= startLine) {
    first = Math.min(first, anchorSpan.start);
    if (anchorSpan.end > last) [last, lastChar] = [anchorSpan.end, document.lineAt(anchorSpan.end).text.length];
  }
  return { range: new Range(first, 0, last, lastChar), reason: `Resolved <${tagName}> by tag depth (L${first + 1}-L${last + 1})` };
}

/** Open (non-self-closing, non-void) minus closing tags; comments are ignored. */
export function markupTagBalance(text: string): number {
  let balance = 0;
  for (const [, closing, name, selfClosing] of blankComments(text).matchAll(ANY_TAG)) {
    if (!selfClosing && !VOID_ELEMENTS.has(name.toLowerCase())) balance += closing ? -1 : 1;
  }
  return balance;
}

function tagNameOf(line?: string): string | undefined {
  return line ? new RegExp(`^<(${TAG_NAME})`).exec(line)?.[1] : undefined;
}

function findLineByOpeningTag(document: TextSnapshot, openingLine?: string): number | undefined {
  if (!openingLine?.startsWith('<')) return undefined;
  const collapse = (s: string) => s.trim().replace(/\s+/g, ' ');
  const hits: number[] = [];
  for (let i = 0; i < document.lineCount; i++) {
    if (collapse(document.lineAt(i).text) === collapse(openingLine)) hits.push(i);
  }
  return hits.length === 1 ? hits[0] : undefined;
}

/** The first same-name tag inside the anchor, else the nearest one above it whose element contains the anchor's start. */
function findStartFromAnchor(document: TextSnapshot, tagName: string, span?: { start: number; end: number }): number | undefined {
  if (!span) return undefined;

  const opening = new RegExp(`<${escapeRegExp(tagName)}(?=[\\s/>]|$)`);
  for (let line = span.start; line <= span.end; line++) {
    if (opening.test(document.lineAt(line).text)) return line;
  }
  for (let line = span.start - 1; line >= 0; line--) {
    if (!opening.test(document.lineAt(line).text)) continue;
    const end = findElementEnd(document, line, tagName);
    return end && end.line >= span.start ? line : undefined;
  }
  return undefined;
}

function findElementEnd(document: TextSnapshot, startLine: number, tagName: string): Position | undefined {
  const startOffset = document.offsetAt(new Position(startLine, 0));
  const text = blankComments(document.getText().slice(startOffset));
  const tag = new RegExp(`<(/)?${escapeRegExp(tagName)}(?=[\\s/>])${ATTRIBUTES}(/)?>`, 'g');

  let depth = 0;
  for (const match of text.matchAll(tag)) {
    const [whole, closing, selfClosing] = match;
    if (depth === 0 && closing) return undefined;
    if (!closing && !selfClosing) depth++;
    else if (closing) depth--;
    if (depth === 0) return document.positionAt(startOffset + match.index! + whole.length);
  }
  return undefined;
}

function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}
