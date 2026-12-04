import { Position, Range, TextSnapshot } from '../text';
import { SymbolResolutionResult } from './types';

export const BRACE_LANGUAGES = new Set([
  'csharp', 'typescript', 'typescriptreact', 'javascript', 'javascriptreact',
  'java', 'c', 'cpp', 'rust', 'go', 'json', 'css', 'scss'
]);

/**
 * Rust: a quote starts a character literal ('x', '\n', '\'') only when an escape, or exactly one character and a
 * closing quote, follow it. Otherwise it is a lifetime or a loop label ('a, 'static, '_, 'outer:) and is plain code.
 */
export function startsRustCharLiteral(text: string, quote: number): boolean {
  const next = text[quote + 1];
  if (next === undefined || next === '\n' || next === '\r') return false;
  if (next === '\\') return true;
  const width = (text.codePointAt(quote + 1) ?? 0) > 0xffff ? 2 : 1;
  return text[quote + 1 + width] === "'";
}

/**
 * Rust: the closing delimiter of a raw string whose opening quote is at `quote` (r"…" closes at ", r#"…"# at "#, also
 * with a b prefix), or undefined when that quote opens an ordinary string. Raw strings have no escapes.
 */
export function rustRawStringTerminator(text: string, quote: number): string | undefined {
  let r = quote - 1;
  while (r >= 0 && text[r] === '#') r--;
  if (text[r] !== 'r') return undefined;
  let before = r - 1;
  if (text[before] === 'b') before--;
  if (before >= 0 && /[A-Za-z0-9_]/.test(text[before])) return undefined;
  return '"' + '#'.repeat(quote - 1 - r);
}

/**
 * Calls `visit` for every character outside strings and comments, in order; stops early when `visit` returns true.
 * `languageId` 'rust' reads lifetimes and raw strings as Rust does; any other language keeps the C-family rules.
 */
export function scanCodeChars(
  text: string,
  visit: (index: number, ch: string) => boolean | void,
  languageId?: string
): void {
  const rust = languageId === 'rust';
  let inSingleQuote = false;
  let inDoubleQuote = false;
  let inBacktick = false;
  let inLineComment = false;
  let inBlockComment = false;
  let rawTerminator: string | undefined;

  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    const next = text[i + 1];

    if (rawTerminator !== undefined) {
      if (text.startsWith(rawTerminator, i)) {
        i += rawTerminator.length - 1;
        rawTerminator = undefined;
      }
      continue;
    }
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
      if (rust && !startsRustCharLiteral(text, i)) continue;
      inSingleQuote = true;
      continue;
    }
    if (ch === '"') {
      rawTerminator = rust ? rustRawStringTerminator(text, i) : undefined;
      if (rawTerminator === undefined) inDoubleQuote = true;
      continue;
    }
    if (ch === '`') {
      inBacktick = true;
      continue;
    }

    if (visit(i, ch) === true) return;
  }
}

export function countCodeBraces(text: string, languageId?: string): { openBraces: number; closeBraces: number } {
  let openBraces = 0;
  let closeBraces = 0;
  scanCodeChars(text, (_, ch) => {
    if (ch === '{') openBraces++;
    else if (ch === '}') closeBraces++;
  }, languageId);
  return { openBraces, closeBraces };
}

/**
 * Index of the first ';' outside strings, comments and nested brackets, or -1 when the text has none.
 */
export function findStatementTerminator(text: string, languageId?: string): number {
  let depth = 0;
  let terminator = -1;
  scanCodeChars(text, (index, ch) => {
    if (ch === '{' || ch === '(' || ch === '[') depth++;
    else if (ch === '}' || ch === ')' || ch === ']') depth--;
    else if (ch === ';' && depth === 0) {
      terminator = index;
      return true;
    }
    return depth < 0;
  }, languageId);
  return terminator;
}

export function isAstRangeHealthy(
  document: TextSnapshot,
  range: Range
): { healthy: boolean; reason: string } {
  const text = document.getText(range).trim();
  if (!text) {
    return { healthy: false, reason: 'AST range is empty.' };
  }

  if (!BRACE_LANGUAGES.has(document.languageId)) {
    return { healthy: true, reason: `Non-brace language (${document.languageId}); trusting AST.` };
  }

  const { openBraces, closeBraces } = countCodeBraces(text, document.languageId);

  if (openBraces === 0 && closeBraces === 0 && text.endsWith(';')) {
    return { healthy: true, reason: 'Expression-bodied or abstract signature ending with semicolon.' };
  }

  if (openBraces === 0) {
    return {
      healthy: false,
      reason: `AST range (L${range.start.line + 1}-L${range.end.line + 1}) has 0 opening braces and does not end with ';'.`
    };
  }

  if (openBraces !== closeBraces) {
    return {
      healthy: false,
      reason: `AST range (L${range.start.line + 1}-L${range.end.line + 1}) has unbalanced braces (open=${openBraces}, close=${closeBraces}).`
    };
  }

  return { healthy: true, reason: `Balanced braces (${openBraces}/${closeBraces}).` };
}

export function scanBalancedBlock(
  document: TextSnapshot,
  declLine: number
): SymbolResolutionResult {
  let startLine = declLine;
  while (startLine > 0) {
    const prevText = document.lineAt(startLine - 1).text.trim();
    if (prevText.startsWith('[') || prevText.startsWith('@') || prevText.startsWith('#[')) {
      startLine--;
    } else {
      break;
    }
  }

  const declIndent = (document.lineAt(declLine).text.match(/^[ \t]*/) ?? [''])[0].length;
  const rust = document.languageId === 'rust';
  let depth = 0;
  let sawOpenBrace = false;
  let inSingleQuote = false;
  let inDoubleQuote = false;
  let inBacktick = false;
  let inBlockComment = false;
  let rawTerminator: string | undefined;

  const siblingBoundaryRegex = new RegExp(
    `^[ \\t]{0,${declIndent}}(?:public|private|protected|internal|static|async|virtual|override|abstract|sealed|function|def|\\[|#\\[|(?:pub|fn|impl|struct|enum|trait|mod)\\b)`
  );
  const parentClosingBraceRegex = new RegExp(`^[ \\t]{0,${Math.max(0, declIndent - 1)}}}`);

  for (let lineIdx = declLine; lineIdx < document.lineCount; lineIdx++) {
    const lineText = document.lineAt(lineIdx).text;

    if (lineIdx > declLine && sawOpenBrace && depth > 0) {
      if (siblingBoundaryRegex.test(lineText) || parentClosingBraceRegex.test(lineText)) {
        let fallbackEndLine = lineIdx - 1;
        while (fallbackEndLine > declLine && document.lineAt(fallbackEndLine).text.trim().length === 0) {
          fallbackEndLine--;
        }
        const range = new Range(new Position(startLine, 0), document.lineAt(fallbackEndLine).range.end);
        return {
          range,
          source: 'BRACE_HEURISTIC',
          isDegradedSignatureOnly: false,
          boundsGuessed: true,
          reason: `Unbalanced braces clamped at sibling/parent boundary on L${lineIdx + 1}.`
        };
      }
    }

    for (let i = 0; i < lineText.length; i++) {
      const ch = lineText[i];
      const next = lineText[i + 1];

      if (rawTerminator !== undefined) {
        if (lineText.startsWith(rawTerminator, i)) {
          i += rawTerminator.length - 1;
          rawTerminator = undefined;
        }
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

      if (ch === '/' && next === '/') break;
      if (ch === '/' && next === '*') {
        inBlockComment = true;
        i++;
        continue;
      }
      if (ch === "'") {
        if (rust && !startsRustCharLiteral(lineText, i)) continue;
        inSingleQuote = true;
        continue;
      }
      if (ch === '"') {
        rawTerminator = rust ? rustRawStringTerminator(lineText, i) : undefined;
        if (rawTerminator === undefined) inDoubleQuote = true;
        continue;
      }
      if (ch === '`') {
        inBacktick = true;
        continue;
      }

      if (ch === '{') {
        depth++;
        sawOpenBrace = true;
      } else if (ch === '}') {
        depth--;
        if (sawOpenBrace && depth === 0) {
          const range = new Range(new Position(startLine, 0), document.lineAt(lineIdx).range.end);
          return {
            range,
            source: 'BRACE_HEURISTIC',
            isDegradedSignatureOnly: false,
            reason: `Matched balanced braces from L${startLine + 1} to L${lineIdx + 1}.`
          };
        }
      } else if (!sawOpenBrace && ch === ';') {
        const range = new Range(new Position(startLine, 0), document.lineAt(lineIdx).range.end);
        return {
          range,
          source: 'BRACE_HEURISTIC',
          isDegradedSignatureOnly: false,
          reason: `Matched semicolon declaration from L${startLine + 1} to L${lineIdx + 1}.`
        };
      }
    }
  }

  return {
    source: 'NONE',
    isDegradedSignatureOnly: false,
    reason: 'Lexical scan reached EOF without closing boundary.'
  };
}