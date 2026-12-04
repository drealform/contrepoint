export function alignIndentation(code: string, targetIndent: string, isNew: boolean): string {
  if (!code) return isNew ? '\n' : '';

  const normalized = code.replace(/\r\n/g, '\n').replace(/\r/g, '\n');
  const rawLines = normalized.split('\n');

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
  const minRest = Math.min(...rest.map((l) => l.leadingSpaces));

  let effectiveFirstIndent = first.leadingSpaces;
  const targetWidth = [...targetIndent].reduce((sum, ch) => sum + (ch === '\t' ? 4 : 1), 0);

  // A first line copied from its first token lost its indent while its continuation lines (an open tag's attributes, an
  // unclosed argument list) kept their file indentation: lines deeper than the target column keep their offset from it.
  if (first.leadingSpaces === 0 && targetWidth > 0 && minRest > targetWidth && continuesOnNextLine(first.content)) {
    effectiveFirstIndent = targetWidth;
  } else if (first.leadingSpaces < minRest) {
    const trimmedFirst = first.content.trim();
    const trimmedSecond = rest[0].content.trim();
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
