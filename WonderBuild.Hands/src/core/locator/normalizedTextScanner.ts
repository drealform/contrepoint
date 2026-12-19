import { Position, TextSnapshot } from '../text';
import { AnchorSearchOptions, MatchSpan } from './types';

export function normalizeLine(line: string): string {
  return line.replace(/\s+/g, ' ').trim();
}

/**
 * Strips markdown code fences and leading/trailing noise that LLMs sometimes inject.
 */
export function sanitizeLlmSnippet(raw: string): string {
  if (!raw) return '';
  let cleaned = raw
    .replace(/\r\n/g, '\n')
    .split('\n')
    .filter((line) => !line.trim().startsWith('```'))
    .join('\n')
    .trim();

  // Heal XML/XAML attribute doubled quotes from LLM verbatim escaping
  if (cleaned.includes('=""') || (cleaned.includes('<') && cleaned.includes('""'))) {
    cleaned = cleaned
      .replace(/=\s*""(?=[^"\s>])/g, '="')
      .replace(/(?<=[^"\s=])""(?=[\s/>])/g, '"');
  }

  return cleaned;
}

/** Modifiers and keywords extractBaseIdentifier skips (built once: it runs for every symbol of a file). */
const IDENTIFIER_KEYWORDS = new Set([
  'public', 'private', 'protected', 'internal', 'static', 'async', 'virtual',
  'override', 'abstract', 'sealed', 'partial', 'readonly', 'const', 'export',
  'default', 'function', 'def', 'fn', 'func', 'class', 'struct', 'interface',
  'record', 'enum', 'void', 'task', 'var', 'let', 'int', 'string', 'bool'
]);

/**
 * Safely extracts the core method/symbol name even if the LLM passes:
 * - "public async Task<List<int>> MyMethod<T>(int a) {"
 * - "Namespace.ClassName.MyMethod"
 * - "MyMethod, OtherMethod" (compound hallucination)
 */
export function extractBaseIdentifier(raw: string): string {
  if (!raw) return '';
  try {
    let cleaned = sanitizeLlmSnippet(raw).split('\n')[0].trim();

    // If LLM emitted comma-separated compound symbols outside parens, take the first one
    const parenIdx = cleaned.indexOf('(');
    if (parenIdx !== -1) {
      cleaned = cleaned.slice(0, parenIdx).trim();
    } else if (cleaned.includes(',')) {
      cleaned = cleaned.split(',')[0].trim();
    }

    // Strip colon inheritance/type annotations (e.g. "MyClass : BaseClass" or TS "myFunc(): void")
    cleaned = cleaned.split(':')[0].trim();

    // Iteratively strip balanced generic brackets <...> so "Task<List<int>> Foo<T>" -> "Task Foo"
    let prev = '';
    while (prev !== cleaned) {
      prev = cleaned;
      cleaned = cleaned.replace(/<[^<>]*>/g, '').trim();
    }

    const tokens = cleaned.match(/[\p{L}_$][\p{L}\p{N}_$]*/gu);
    if (!tokens || tokens.length === 0) {
      return cleaned.toLowerCase();
    }

    // Filter out common language modifiers/keywords in case the LLM passed "public class" or similar
    const meaningful = tokens.filter((t) => !IDENTIFIER_KEYWORDS.has(t.toLowerCase()));
    const chosen = meaningful.length > 0 ? meaningful[meaningful.length - 1] : tokens[tokens.length - 1];
    return chosen.toLowerCase();
  } catch {
    return raw.trim().toLowerCase();
  }
}

export function extractParentQualifier(raw: string): string | undefined {
  if (!raw) return undefined;
  try {
    let cleaned = sanitizeLlmSnippet(raw).split('(')[0].split(':')[0];
    let prev = '';
    while (prev !== cleaned) {
      prev = cleaned;
      cleaned = cleaned.replace(/<[^<>]*>/g, '');
    }
    // Only extract a parent qualifier if dot-notation was used (e.g. "MyClass.MyMethod")
    if (!cleaned.includes('.')) return undefined;
    const parts = cleaned.split('.').map((p) => p.trim()).filter(Boolean);
    if (parts.length >= 2) {
      const parentTokens = parts[parts.length - 2].match(/[\p{L}_$][\p{L}\p{N}_$]*/gu);
      return parentTokens ? parentTokens[parentTokens.length - 1].toLowerCase() : undefined;
    }
  } catch {
    // Ignore malformed input
  }
  return undefined;
}

export function normalizeSignatureTokens(text: string): string {
  return text
    .replace(/\r\n/g, ' ')
    .replace(/\n/g, ' ')
    .replace(/\s+/g, ' ')
    .replace(/\s*([\(\)\[\]\{\}<>,:;])\s*/g, '$1')
    .trim()
    .toLowerCase();
}

export function findNormalizedAnchorRange(
  document: TextSnapshot,
  anchorText: string,
  startLine: number = 0,
  endLine: number = document.lineCount - 1,
  options?: AnchorSearchOptions
): MatchSpan | null {
  const strict = Boolean(options?.strict);
  const cleaned = sanitizeLlmSnippet(anchorText);
  const normalizedAnchorLines = cleaned
    .split('\n')
    .map(normalizeLine)
    .filter((l) => l.length > 0);

  if (normalizedAnchorLines.length === 0) {
    return null;
  }

  const safeStart = Math.max(0, startLine);
  const safeEnd = Math.min(document.lineCount - 1, endLine);
  const anchorLen = normalizedAnchorLines.length;

  // 1. Strict line-by-line normalized match
  const exactMatches: MatchSpan[] = [];
  for (let currentLine = safeStart; currentLine <= safeEnd - anchorLen + 1; currentLine++) {
    const startLineText = normalizeLine(document.lineAt(currentLine).text);
    if (startLineText.length === 0 || startLineText !== normalizedAnchorLines[0]) {
      continue;
    }

    let matches = true;
    let matchedDocEndLine = currentLine;
    let anchorIdx = 0;

    for (let offset = 0; currentLine + offset <= safeEnd && anchorIdx < anchorLen; offset++) {
      const docLineText = normalizeLine(document.lineAt(currentLine + offset).text);
      if (docLineText.length === 0) continue;

      if (docLineText !== normalizedAnchorLines[anchorIdx]) {
        matches = false;
        break;
      }

      matchedDocEndLine = currentLine + offset;
      anchorIdx++;
    }

    if (matches && anchorIdx === anchorLen) {
      const endLineObj = document.lineAt(matchedDocEndLine);
      exactMatches.push({
        startPos: new Position(currentLine, 0),
        endPos: endLineObj.range.end,
        isPartialFallback: false
      });
    }
  }

  if (exactMatches.length > 0) {
    return {
      ...exactMatches[0],
      matchCount: exactMatches.length
    };
  }
  if (options?.exactOnly) {
    return null;
  }

  // 2. Resilient Fallback: Punctuation-agnostic & substring match (handles trailing '{' omissions or slight LLM drift)
  const tokenAnchorLines = normalizedAnchorLines
    .map(normalizeSignatureTokens)
    .filter((l) => l.length > 2); // Ignore solitary '{' or '}' lines

  if (tokenAnchorLines.length === 0) {
    return null;
  }

  if (strict) {
    // In strict mode (Direct Apply), require all token lines to match consecutively without guessing or partial line drops
    const strictTokenMatches: MatchSpan[] = [];
    for (let currentLine = safeStart; currentLine <= safeEnd; currentLine++) {
      const firstDocToken = normalizeSignatureTokens(document.lineAt(currentLine).text);
      if (firstDocToken.length <= 2) continue;
      if (!firstDocToken.includes(tokenAnchorLines[0]) && !tokenAnchorLines[0].includes(firstDocToken)) {
        continue;
      }

      let allTokenLinesMatched = true;
      let lastMatchedDocLine = currentLine;
      let docScanLine = currentLine + 1;
      const maxScanLimit = Math.min(safeEnd, currentLine + Math.max(normalizedAnchorLines.length * 3, 30));

      for (let aIdx = 1; aIdx < tokenAnchorLines.length; aIdx++) {
        const aToken = tokenAnchorLines[aIdx];
        let foundNext = false;
        for (let d = docScanLine; d <= maxScanLimit; d++) {
          const docToken = normalizeSignatureTokens(document.lineAt(d).text);
          if (docToken.length <= 2) continue;
          if (docToken.includes(aToken) || aToken.includes(docToken)) {
            lastMatchedDocLine = d;
            docScanLine = d + 1;
            foundNext = true;
            break;
          } else {
            break;
          }
        }
        if (!foundNext) {
          allTokenLinesMatched = false;
          break;
        }
      }

      if (allTokenLinesMatched) {
        const endLine = extendOverClosingLines(document, normalizedAnchorLines, lastMatchedDocLine, safeEnd);
        strictTokenMatches.push({
          startPos: new Position(currentLine, 0),
          endPos: document.lineAt(endLine).range.end,
          isPartialFallback: false
        });
      }
    }

    if (strictTokenMatches.length === 0) {
      return null;
    }

    return {
      ...strictTokenMatches[0],
      matchCount: strictTokenMatches.length
    };
  }

  for (let candidateIdx = 0; candidateIdx < tokenAnchorLines.length; candidateIdx++) {
    const anchorTokenLine = tokenAnchorLines[candidateIdx];
    for (let currentLine = safeStart; currentLine <= safeEnd; currentLine++) {
      const docTokenLine = normalizeSignatureTokens(document.lineAt(currentLine).text);
      if (docTokenLine.length <= 2) continue;

      if (docTokenLine.includes(anchorTokenLine) || anchorTokenLine.includes(docTokenLine)) {
        const matchedStart = Math.max(safeStart, currentLine - candidateIdx);

        // Advance through document to track subsequence of anchor tokens, accounting for multiline expansion
        let lastMatchedDocLine = matchedStart;
        let docScanLine = matchedStart;
        let matchedLineCount = 0;
        const maxScanLimit = Math.min(safeEnd, matchedStart + Math.max(normalizedAnchorLines.length * 4, 100));

        for (let aIdx = candidateIdx; aIdx < tokenAnchorLines.length; aIdx++) {
          const aToken = tokenAnchorLines[aIdx];
          for (let d = docScanLine; d <= maxScanLimit; d++) {
            const docToken = normalizeSignatureTokens(document.lineAt(d).text);
            if (docToken.length > 2 && (docToken.includes(aToken) || aToken.includes(docToken))) {
              lastMatchedDocLine = d;
              docScanLine = d;
              matchedLineCount++;
              break;
            }
          }
        }

        const isPartial = candidateIdx > 0 || matchedLineCount < tokenAnchorLines.length;
        const resolvedEnd = lastMatchedDocLine > matchedStart
          ? extendOverClosingLines(document, normalizedAnchorLines, lastMatchedDocLine, safeEnd)
          : Math.min(safeEnd, matchedStart + normalizedAnchorLines.length - 1);

        return {
          startPos: new Position(matchedStart, 0),
          endPos: document.lineAt(resolvedEnd).range.end,
          isPartialFallback: isPartial,
          matchCount: 1
        };
      }
    }
  }

  return null;
}
/**
 * The token fallback skips short lines ('}', ');'), so a match ends at the anchor's last token line. The anchor's
 * closing lines after it belong to the span too: they are taken in order while the document's next non-blank lines
 * equal them, or replacing the span would leave them behind (an extra '}').
 */
function extendOverClosingLines(document: TextSnapshot, anchorLines: string[], lastMatchedLine: number, safeEnd: number): number {
  let first = anchorLines.length;
  while (first > 0 && normalizeSignatureTokens(anchorLines[first - 1]).length <= 2) first--;

  let end = lastMatchedLine;
  let line = lastMatchedLine + 1;
  for (let i = first; i < anchorLines.length; i++) {
    while (line <= safeEnd && normalizeLine(document.lineAt(line).text).length === 0) line++;
    if (line > safeEnd || normalizeLine(document.lineAt(line).text) !== anchorLines[i]) break;
    end = line++;
  }
  return end;
}

/** Lines of the anchor when it matches the document exactly once (strict whitespace-normalized match). */
export function findUniqueAnchorLines(document: TextSnapshot, anchor?: string): { start: number; end: number } | undefined {
  if (!anchor?.trim()) return undefined;
  const span = findNormalizedAnchorRange(document, anchor, 0, document.lineCount - 1, { strict: true });
  return span && (span.matchCount ?? 1) === 1 ? { start: span.startPos.line, end: span.endPos.line } : undefined;
}
