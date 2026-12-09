import { regexLiteralEndOnLine, rustRawStringTerminator, startsRustCharLiteral } from './locator/braceScanner';

export function alignIndentation(code: string, targetIndent: string, isNew: boolean, languageId?: string): string {
  if (!code) return isNew ? '\n' : '';

  const normalized = code.replace(/\r\n/g, '\n').replace(/\r/g, '\n');
  const rawLines = normalized.split('\n');
  const verbatimLines = findMultilineStringLines(rawLines, languageId);

  interface LineInfo {
    index: number;
    leadingSpaces: number;
    content: string;
  }

  const nonBlankLines: LineInfo[] = [];
  for (let i = 0; i < rawLines.length; i++) {
    const raw = rawLines[i];
    const match = raw.match(/^[ \t]*/);
    const leadingWs = match ? match[0] : '';
    const content = raw.slice(leadingWs.length);
    if (content.trim().length === 0) continue;

    let spaceCount = 0;
    for (const ch of leadingWs) {
      spaceCount += ch === '\t' ? 4 : 1;
    }

    nonBlankLines.push({
      index: i,
      leadingSpaces: spaceCount,
      content: content.trimEnd()
    });
  }

  if (nonBlankLines.length === 0) {
    return isNew ? '\n' : '';
  }

  if (nonBlankLines.length === 1) {
    const single = nonBlankLines[0];
    const res = `${targetIndent}${single.content}`;
    return isNew ? `${res}\n` : res;
  }

  const first = nonBlankLines[0];
  const rest = nonBlankLines.slice(1);
  const alignableRest = rest.filter((l) => !verbatimLines.has(l.index));
  const minRest = alignableRest.length > 0
    ? Math.min(...alignableRest.map((l) => l.leadingSpaces))
    : first.leadingSpaces;

  let effectiveFirstIndent = first.leadingSpaces;
  const targetWidth = [...targetIndent].reduce((sum, ch) => sum + (ch === '\t' ? 4 : 1), 0);

  // A first line copied from its first token lost its indent while its continuation lines (an open tag's attributes, an
  // unclosed argument list) kept their file indentation: lines deeper than the target column keep their offset from it.
  if (first.leadingSpaces === 0 && targetWidth > 0 && minRest > targetWidth && continuesOnNextLine(first.content)) {
    effectiveFirstIndent = targetWidth;
  } else if (first.leadingSpaces < minRest) {
    const trimmedFirst = first.content.trim();
    const trimmedSecond = alignableRest[0].content.trim();
    const isPythonBlockOpener = trimmedFirst.endsWith(':');
    const isBracedBlockOpener = trimmedFirst.endsWith('{');
    const isControlKeyword = /^(if|else|for|while|do|switch|case|default|foreach)\b/.test(trimmedFirst);
    const isLegitimateOpener =
      (isPythonBlockOpener || isBracedBlockOpener || isControlKeyword) &&
      (minRest - first.leadingSpaces) <= 4;

    const isStatementTerminator = trimmedFirst.endsWith(';');
    const isAttributeOrDecorator =
      (trimmedFirst.startsWith('[') && trimmedFirst.endsWith(']')) ||
      trimmedFirst.startsWith('@');
    const isSecondLineBrace = trimmedSecond.startsWith('{') || trimmedSecond.startsWith('}');
    const isLargeGap = (minRest - first.leadingSpaces) >= 6;

    if (
      (first.leadingSpaces === 0 && !isLegitimateOpener) ||
      isStatementTerminator ||
      isAttributeOrDecorator ||
      isSecondLineBrace ||
      isLargeGap
    ) {
      effectiveFirstIndent = minRest;
    }
  } else if (first.leadingSpaces > minRest) {
    const trimmedFirst = first.content.trim();
    const isStatementTerminator = trimmedFirst.endsWith(';');
    const isLargeGap = (first.leadingSpaces - minRest) >= 4;
    if (isStatementTerminator || isLargeGap) {
      effectiveFirstIndent = minRest;
    }
  }

  const baseIndent = Math.min(effectiveFirstIndent, minRest);
  const useTabs = targetIndent.includes('\t');

  const resultLines = rawLines.map((raw, idx) => {
    // Continuation lines of a multi-line string literal keep their exact characters and whitespace.
    if (verbatimLines.has(idx)) return raw;
    if (raw.trim().length === 0) return '';

    let lineIndent: number;
    let content: string;

    if (idx === first.index) {
      lineIndent = effectiveFirstIndent;
      content = first.content;
    } else {
      const match = raw.match(/^[ \t]*/);
      const leadingWs = match ? match[0] : '';
      let spaceCount = 0;
      for (const ch of leadingWs) {
        spaceCount += ch === '\t' ? 4 : 1;
      }
      lineIndent = spaceCount;
      content = raw.slice(leadingWs.length).trimEnd();
    }

    const relativeIndent = Math.max(0, lineIndent - baseIndent);

    let indentSuffix = '';
    if (relativeIndent > 0) {
      if (useTabs) {
        const tabs = Math.floor(relativeIndent / 4);
        const rem = relativeIndent % 4;
        indentSuffix = '\t'.repeat(tabs) + ' '.repeat(rem);
      } else {
        indentSuffix = ' '.repeat(relativeIndent);
      }
    }

    return `${targetIndent}${indentSuffix}${content}`;
  });

  let result = resultLines.join('\n');
  if (isNew) {
    result = `${result}\n`;
  }
  return result;
}

/** True when the line is unfinished: a markup tag left open, or more '(' / '[' opened than closed. */
function continuesOnNextLine(line: string): boolean {
  const lastTag = line.slice(line.lastIndexOf('<'));
  if (/^<[A-Za-z_]/.test(lastTag) && !lastTag.includes('>')) return true;

  const count = (ch: string) => line.split(ch).length - 1;
  return count('(') > count(')') || count('[') > count(']');
}

/** Languages whose backtick opens a string that may span lines (template literals, Go raw strings). */
const BACKTICK_STRING_LANGUAGES = new Set([
  'javascript', 'javascriptreact', 'typescript', 'typescriptreact', 'go', 'vue', 'svelte'
]);

type MultilineMode =
  | 'none'
  | 'blockComment'
  | 'backtick'
  | 'csharpVerbatim'
  | 'tripleDouble'
  | 'tripleSingle'
  | 'pythonDocstring'
  | 'rustRaw'
  | 'csharpRaw';

/**
 * Indices of continuation lines inside multi-line string literals whose leading/trailing whitespace is part of the
 * runtime string value (backtick template/raw strings, C# `@"..."`, Python/triple-quoted strings, Rust raw strings).
 * C# raw string literals (`"""`) are tracked so inner quotes do not desync state, but are NOT marked verbatim because
 * C# strips indentation based on the closing `"""` column (shifting code deeper without interior lines causes CS8997).
 */
function findMultilineStringLines(rawLines: string[], languageId?: string): Set<number> {
  const verbatim = new Set<number>();
  const lang = languageId?.toLowerCase();
  const isPython = lang === 'python';
  const isCsharp = lang === 'csharp';
  const isGo = lang === 'go';
  const isRust = lang === 'rust';
  const isCpp = lang === 'cpp';
  // Only where a backtick delimits a string that may span lines. Elsewhere it is an escape or a line continuation
  // (PowerShell), a command or an identifier quote, and reading it as a string would freeze the lines after it.
  const supportsBacktick = lang === undefined || BACKTICK_STRING_LANGUAGES.has(lang);

  let mode: MultilineMode = 'none';
  let terminator = '';

  // Lines of a string that is still open: they become verbatim only once it closes. A string the snippet never
  // closes is a misread (a backtick inside a regex literal or a comment), and keeping every line after it verbatim
  // would leave the rest of the snippet at its old indentation.
  const pending: number[] = [];
  let settledMode: MultilineMode = 'none';
  const settle = (): void => {
    if (settledMode !== 'none' && mode === 'none') {
      for (const idx of pending) verbatim.add(idx);
      pending.length = 0;
    }
    settledMode = mode;
  };

  for (let lineIdx = 0; lineIdx < rawLines.length; lineIdx++) {
    if (
      lineIdx > 0 &&
      (mode === 'backtick' ||
        mode === 'csharpVerbatim' ||
        mode === 'tripleDouble' ||
        mode === 'tripleSingle' ||
        mode === 'rustRaw')
    ) {
      pending.push(lineIdx);
    }

    const line = rawLines[lineIdx];
    for (let i = 0; i < line.length; i++) {
      settle();
      const ch = line[i];
      const next = line[i + 1];

      if (mode === 'blockComment') {
        if (ch === '*' && next === '/') {
          mode = 'none';
          i++;
        }
        continue;
      }
      if (mode === 'backtick') {
        if (!isGo && ch === '\\') i++;
        else if (ch === '`') mode = 'none';
        continue;
      }
      if (mode === 'csharpVerbatim') {
        if (ch === '"' && next === '"') i++;
        else if (ch === '"') mode = 'none';
        continue;
      }
      if (mode === 'tripleDouble') {
        if (ch === '\\') i++;
        else if (line.startsWith('"""', i)) {
          mode = 'none';
          i += 2;
        }
        continue;
      }
      if (mode === 'tripleSingle') {
        if (ch === '\\') i++;
        else if (line.startsWith("'''", i)) {
          mode = 'none';
          i += 2;
        }
        continue;
      }
      if (mode === 'pythonDocstring') {
        if (ch === '\\') i++;
        else if (line.startsWith(terminator, i)) {
          i += terminator.length - 1;
          mode = 'none';
          terminator = '';
        }
        continue;
      }
      if (mode === 'rustRaw' || mode === 'csharpRaw') {
        if (line.startsWith(terminator, i)) {
          i += terminator.length - 1;
          mode = 'none';
          terminator = '';
        }
        continue;
      }

      if (isPython && ch === '#') break;
      if (!isPython && ch === '/' && next === '/') break;
      if (!isPython && ch === '/' && next === '*') {
        mode = 'blockComment';
        i++;
        continue;
      }

      // Check C# verbatim `@"` BEFORE triple-quote raw strings so `@""""` opens a verbatim string, not a raw string.
      if (
        ch === '"' &&
        (isCsharp || lang === undefined) &&
        ((i >= 1 && line[i - 1] === '@') || (i >= 2 && line[i - 1] === '$' && line[i - 2] === '@'))
      ) {
        mode = 'csharpVerbatim';
        continue;
      }

      if (line.startsWith('"""', i)) {
        if (isCsharp) {
          let end = i;
          while (end < line.length && line[end] === '"') end++;
          terminator = '"'.repeat(end - i);
          mode = 'csharpRaw';
          i = end - 1;
        } else if (isPython && /^[ \t]*(?:[rRuUfFbB]{0,2})$/.test(line.slice(0, i))) {
          // Statement-level Python docstring shifts uniformly with its enclosing function/class.
          mode = 'pythonDocstring';
          terminator = '"""';
          i += 2;
        } else {
          mode = 'tripleDouble';
          i += 2;
        }
        continue;
      }
      if (line.startsWith("'''", i)) {
        if (isPython && /^[ \t]*(?:[rRuUfFbB]{0,2})$/.test(line.slice(0, i))) {
          mode = 'pythonDocstring';
          terminator = "'''";
        } else {
          mode = 'tripleSingle';
        }
        i += 2;
        continue;
      }

      // A JS/TS regex literal is skipped whole: a backtick or a quote inside it (/`/g) opens no string.
      if (ch === '/') {
        const regexEnd = regexLiteralEndOnLine(line, i, lang);
        if (regexEnd > i) {
          i = regexEnd;
          continue;
        }
      }

      if (supportsBacktick && ch === '`') {
        mode = 'backtick';
        continue;
      }

      if (ch === '"') {
        if (isRust) {
          const rustTerm = rustRawStringTerminator(line, i);
          if (rustTerm !== undefined) {
            mode = 'rustRaw';
            terminator = rustTerm;
            continue;
          }
        }
        i = skipSingleLineString(line, i, '"');
        continue;
      }

      if (ch === "'") {
        if (isRust && !startsRustCharLiteral(line, i)) continue;
        if (isCpp && i > 0 && i + 1 < line.length && /[0-9A-Fa-f]/.test(line[i - 1]) && /[0-9A-Fa-f]/.test(line[i + 1])) continue;
        i = skipSingleLineString(line, i, "'");
      }
    }
    settle();
  }

  return verbatim;
}

function skipSingleLineString(line: string, start: number, quote: string): number {
  for (let i = start + 1; i < line.length; i++) {
    if (line[i] === '\\') i++;
    else if (line[i] === quote) return i;
  }
  return line.length - 1;
}
