import { Position, Range, TextSnapshot } from '../text';
import { SymbolKind } from '../symbols';
import { SymbolResolutionResult } from './types';

export const BRACE_LANGUAGES = new Set([
  'csharp', 'typescript', 'typescriptreact', 'javascript', 'javascriptreact',
  'java', 'c', 'cpp', 'rust', 'go', 'json', 'css', 'scss'
]);

/** Languages in BRACE_LANGUAGES where declarations routinely omit a trailing semicolon (ASI or Go). */
const SEMICOLON_OPTIONAL_LANGUAGES = new Set([
  'go', 'typescript', 'typescriptreact', 'javascript', 'javascriptreact'
]);

const REGEX_LANGUAGES = new Set([
  'javascript', 'javascriptreact', 'typescript', 'typescriptreact'
]);

const JSX_LANGUAGES = new Set(['javascriptreact', 'typescriptreact']);

const REGEX_PRECEDING_KEYWORDS = new Set([
  'return', 'case', 'typeof', 'in', 'of', 'throw', 'yield', 'await', 'delete', 'void', 'new', 'else'
]);

/** Symbol kinds that normally own a braced body (or end with ';' when abstract/extern/expression-bodied). */
const BODY_SYMBOL_KINDS = new Set<SymbolKind>([
  SymbolKind.Class,
  SymbolKind.Struct,
  SymbolKind.Interface,
  SymbolKind.Enum,
  SymbolKind.Namespace,
  SymbolKind.Module,
  SymbolKind.Method,
  SymbolKind.Constructor,
  SymbolKind.Function,
  SymbolKind.Operator
]);

/** Symbol kinds that always require braces even in semicolon-optional languages (a cut-off header is unhealthy). */
const ALWAYS_BRACED_KINDS = new Set<SymbolKind>([
  SymbolKind.Class,
  SymbolKind.Enum,
  SymbolKind.Namespace,
  SymbolKind.Module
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
 * C#: the closing delimiter of a raw string literal whose opening run of 3+ quotes starts at `quote` (e.g. `"""`),
 * or undefined when that quote does not open a raw string. Raw strings have no backslash escapes.
 */
function csharpRawStringTerminator(text: string, quote: number): string | undefined {
  let end = quote;
  while (end < text.length && text[end] === '"') end++;
  const count = end - quote;
  return count >= 3 ? '"'.repeat(count) : undefined;
}

/** C#: true when the quote at `quote` opens a verbatim string (`@"..."`, `$@"..."`, `@$"..."`). */
function isCsharpVerbatimStringStart(text: string, quote: number): boolean {
  if (quote >= 1 && text[quote - 1] === '@') return true;
  return quote >= 2 && text[quote - 1] === '$' && text[quote - 2] === '@';
}

/** C++14+: true when `'` at `quote` is a numeric digit separator (e.g. `1'000'000`, `0xFF'FF`). */
function isCppDigitSeparator(text: string, quote: number): boolean {
  const prev = text[quote - 1];
  const next = text[quote + 1];
  return prev !== undefined && next !== undefined && /[0-9A-Fa-f]/.test(prev) && /[0-9A-Fa-f]/.test(next);
}

/** Scans a single-line JS/TS regex literal starting at `/`; returns the closing `/` index, or -1 if unclosed on the line. */
function findRegexLiteralEnd(text: string, start: number): number {
  let inCharClass = false;
  for (let i = start + 1; i < text.length; i++) {
    const ch = text[i];
    if (ch === '\n' || ch === '\r') return -1;
    if (ch === '\\') {
      i++;
      continue;
    }
    if (inCharClass) {
      if (ch === ']') inCharClass = false;
      continue;
    }
    if (ch === '[') {
      inCharClass = true;
      continue;
    }
    if (ch === '/') return i;
  }
  return -1;
}

/**
 * JS/TS: whether a '/' can start a regex literal, judged by the code before it. `last` is the last code character
 * before the slash, `beforeLast` the character right before that one, `lastWord` the word the slash follows (if any)
 * and `next` the character after the slash.
 *
 * INVARIANT: a slash after '<' or a bare '>' is never a regex. It is a JSX closing tag ('</li>') or the end of a
 * self-closing one ('/>'); read as a regex, it runs to the next slash on the line and hides the brackets between them
 * (`{items.map(i => <li>{i}</li>)}</ul>` then counts as unbalanced). Only '=>' lets a regex follow a '>'.
 */
function canStartRegex(last: string, beforeLast: string, lastWord: string, next: string | undefined, isJsx: boolean): boolean {
  if (isJsx && next === '>') return false;
  if (REGEX_PRECEDING_KEYWORDS.has(lastWord)) return true;
  if (last === '') return true;
  if (last === '>') return beforeLast === '=';
  // 'i++ / 2' and 'i-- / 2' divide; a regex follows a single '+' or '-'.
  if ((last === '+' || last === '-') && beforeLast === last) return false;
  return '=([,!|&?:;{}+-*%^~'.includes(last);
}

/**
 * JS/TS: the index of the closing '/' of the regex literal that starts at `slash` on this line, or -1 when that slash
 * starts none (a division, a JSX tag, another language). Judged by the code before it on the same line.
 */
export function regexLiteralEndOnLine(line: string, slash: number, languageId: string | undefined): number {
  const lang = languageId?.toLowerCase();
  if (lang === undefined || !REGEX_LANGUAGES.has(lang)) return -1;
  let j = slash - 1;
  while (j >= 0 && (line[j] === ' ' || line[j] === '\t')) j--;
  const last = j >= 0 ? line[j] : '';
  const beforeLast = j >= 1 ? line[j - 1] : '';
  let wordStart = j;
  while (wordStart >= 0 && /[A-Za-z0-9_$]/.test(line[wordStart])) wordStart--;
  const lastWord = line.slice(wordStart + 1, j + 1);
  if (!canStartRegex(last, beforeLast, lastWord, line[slash + 1], JSX_LANGUAGES.has(lang))) return -1;
  return findRegexLiteralEnd(line, slash);
}

/**
 * Calls `visit` for every character outside strings and comments, in order; stops early when `visit` returns true.
 * Handles language-specific literals for `rust`, `csharp`, `go`, `cpp`, `css`/`scss`, and JS/TS/JSX; others use C-family rules.
 */
export function scanCodeChars(
  text: string,
  visit: (index: number, ch: string) => boolean | void,
  languageId?: string
): void {
  const rust = languageId === 'rust';
  const csharp = languageId === 'csharp';
  const go = languageId === 'go';
  const cpp = languageId === 'cpp';
  const isCss = languageId === 'css';
  const isScss = languageId === 'scss';
  const isRegexLang = languageId !== undefined && REGEX_LANGUAGES.has(languageId);
  const isJsx = languageId !== undefined && JSX_LANGUAGES.has(languageId);
  let inSingleQuote = false;
  let inDoubleQuote = false;
  let inVerbatimDoubleQuote = false;
  let inBacktick = false;
  let inLineComment = false;
  let inBlockComment = false;
  let rawTerminator: string | undefined;
  let lastNonWsChar = '';
  // The character right before lastNonWsChar (it may be whitespace): tells '=>' from '>' and 'i++' from '+'.
  let beforeLastNonWsChar = '';
  let lastWord = '';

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
    if (inVerbatimDoubleQuote) {
      if (ch === '"' && next === '"') i++;
      else if (ch === '"') inVerbatimDoubleQuote = false;
      continue;
    }
    if (inDoubleQuote) {
      if (ch === '\\') i++;
      else if (ch === '"') inDoubleQuote = false;
      continue;
    }
    if (inBacktick) {
      if (!go && ch === '\\') i++;
      else if (ch === '`') inBacktick = false;
      continue;
    }

    if (ch === '/' && next === '/' && !isCss && !(isScss && (text[i - 1] === ':' || text[i - 1] === '('))) {
      inLineComment = true;
      i++;
      continue;
    }
    if (ch === '/' && next === '*') {
      inBlockComment = true;
      i++;
      continue;
    }
    if (ch === '/' && isRegexLang && canStartRegex(lastNonWsChar, beforeLastNonWsChar, lastWord, next, isJsx)) {
      const regexEnd = findRegexLiteralEnd(text, i);
      if (regexEnd > i) {
        i = regexEnd;
        lastNonWsChar = '/';
        lastWord = '';
        continue;
      }
    }
    if (ch === "'") {
      if (rust && !startsRustCharLiteral(text, i)) continue;
      if (cpp && isCppDigitSeparator(text, i)) continue;
      // In JSX/TSX text (`<p>Don't</p>`), an apostrophe immediately after an identifier char (not a JS keyword) cannot open a string.
      if (isJsx && i > 0 && /[A-Za-z0-9_]/.test(text[i - 1]) && !REGEX_PRECEDING_KEYWORDS.has(lastWord)) continue;
      inSingleQuote = true;
      lastNonWsChar = "'";
      lastWord = '';
      continue;
    }
    if (ch === '"') {
      lastNonWsChar = '"';
      lastWord = '';
      if (rust) {
        rawTerminator = rustRawStringTerminator(text, i);
        if (rawTerminator !== undefined) continue;
      } else if (csharp) {
        // Check verbatim `@"` BEFORE raw `"""` so `@""""` (a 1-char `"` string) is not misread as a raw string opener.
        if (isCsharpVerbatimStringStart(text, i)) {
          inVerbatimDoubleQuote = true;
          continue;
        }
        rawTerminator = csharpRawStringTerminator(text, i);
        if (rawTerminator !== undefined) {
          i += rawTerminator.length - 1;
          continue;
        }
      }
      inDoubleQuote = true;
      continue;
    }
    if (ch === '`') {
      inBacktick = true;
      lastNonWsChar = '`';
      lastWord = '';
      continue;
    }

    if (ch !== ' ' && ch !== '\t' && ch !== '\n' && ch !== '\r') {
      if (/[A-Za-z0-9_$]/.test(ch)) {
        lastWord = /[A-Za-z0-9_$]/.test(text[i - 1] ?? '') ? lastWord + ch : ch;
      } else {
        lastWord = '';
      }
      lastNonWsChar = ch;
      beforeLastNonWsChar = text[i - 1] ?? '';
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
  range: Range,
  symbolKind?: SymbolKind
): { healthy: boolean; reason: string } {
  const text = document.getText(range).trim();
  if (!text) {
    return { healthy: false, reason: 'AST range is empty.' };
  }

  if (!BRACE_LANGUAGES.has(document.languageId)) {
    return { healthy: true, reason: `Non-brace language (${document.languageId}); trusting AST.` };
  }

  let openBraces = 0;
  let closeBraces = 0;
  let openParens = 0;
  let closeParens = 0;
  let openBrackets = 0;
  let closeBrackets = 0;
  scanCodeChars(text, (_, ch) => {
    if (ch === '{') openBraces++;
    else if (ch === '}') closeBraces++;
    else if (ch === '(') openParens++;
    else if (ch === ')') closeParens++;
    else if (ch === '[') openBrackets++;
    else if (ch === ']') closeBrackets++;
  }, document.languageId);

  if (openBraces !== closeBraces) {
    return {
      healthy: false,
      reason: `AST range (L${range.start.line + 1}-L${range.end.line + 1}) has unbalanced braces (open=${openBraces}, close=${closeBraces}).`
    };
  }

  if (openBraces > 0) {
    return { healthy: true, reason: `Balanced braces (${openBraces}/${closeBraces}).` };
  }

  if (text.endsWith(';')) {
    return { healthy: true, reason: 'Expression-bodied or abstract signature ending with semicolon.' };
  }

  // A range with no braces that stops right before a '{' was cut before its own body (a method header, a property
  // without its accessors): replacing it would leave the old body behind. A declaration that really has no body is
  // followed by the next member, a separator or the parent's '}'.
  if (nextNonWhitespaceAfter(document, range.end) === '{') {
    return {
      healthy: false,
      reason: `AST range (L${range.start.line + 1}-L${range.end.line + 1}) has 0 opening braces and stops before its '{'.`
    };
  }

  const balancedGroupings = openParens === closeParens && openBrackets === closeBrackets;
  if (balancedGroupings && symbolKind !== undefined && !BODY_SYMBOL_KINDS.has(symbolKind)) {
    return { healthy: true, reason: 'Non-body declaration without braces or trailing semicolon.' };
  }

  // Semicolon-optional brace languages (Go, ASI TS/JS) routinely omit ';' on valid declarations (type aliases,
  // arrow functions, ambient/abstract signatures) that have no braces, while concrete function/class headers cut off
  // before their '{' remain unhealthy.
  if (
    balancedGroupings &&
    SEMICOLON_OPTIONAL_LANGUAGES.has(document.languageId) &&
    !(symbolKind !== undefined && ALWAYS_BRACED_KINDS.has(symbolKind)) &&
    !/(?:[(,=]|=>)$/.test(text) &&
    !isTruncatedBodyHeader(text, document.languageId)
  ) {
    return { healthy: true, reason: `Semicolon-optional declaration (${document.languageId}) without braces.` };
  }

  return {
    healthy: false,
    reason: `AST range (L${range.start.line + 1}-L${range.end.line + 1}) has 0 opening braces and does not end with ';'.`
  };
}

/** The first non-whitespace character at or after `position`; '' when only whitespace is left in the document. */
function nextNonWhitespaceAfter(document: TextSnapshot, position: Position): string {
  for (let line = Math.max(0, position.line); line < document.lineCount; line++) {
    const lineText = document.lineAt(line).text;
    const rest = line === position.line ? lineText.slice(position.character) : lineText;
    const at = rest.search(/\S/);
    if (at >= 0) return rest[at];
  }
  return '';
}

/** True when a brace-less TS/JS/Go range looks like a concrete function/class header cut off before its `{`. */
function isTruncatedBodyHeader(text: string, languageId: string): boolean {
  if (/^\s*(?:export\s+)?(?:default\s+)?(?:abstract\s+)?class\b/.test(text)) return true;
  if (languageId === 'go') {
    return /^\s*func\b/.test(text);
  }
  return /^\s*(?:export\s+)?(?:default\s+)?(?:async\s+)?function\b/.test(text) && !text.includes('=>');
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
    `^[ \\t]{0,${declIndent}}(?:public|private|protected|internal|static|async|virtual|override|abstract|sealed|export|const|let|var|type|interface|class|function|func|package|def|\\[|#\\[|(?:pub|fn|impl|struct|enum|trait|mod)\\b)`
  );
  // A column-0 declaration has no enclosing parent block; matching `^}` at declIndent === 0 would clamp off its own closing brace.
  const parentClosingBraceRegex = declIndent > 0 ? new RegExp(`^[ \\t]{0,${declIndent - 1}}}`) : null;

  for (let lineIdx = declLine; lineIdx < document.lineCount; lineIdx++) {
    const lineText = document.lineAt(lineIdx).text;

    if (
      lineIdx > declLine &&
      (siblingBoundaryRegex.test(lineText) || (parentClosingBraceRegex !== null && parentClosingBraceRegex.test(lineText)))
    ) {
      if (!sawOpenBrace) {
        // Reached the next declaration without ever seeing '{' or ';': stop rather than swallowing the next block.
        return {
          source: 'NONE',
          isDegradedSignatureOnly: false,
          reason: `Reached sibling/parent boundary on L${lineIdx + 1} before finding '{' or ';'.`
        };
      }
      if (depth > 0) {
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