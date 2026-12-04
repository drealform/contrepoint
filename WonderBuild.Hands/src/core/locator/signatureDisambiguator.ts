import { TextSnapshot } from '../text';
import { DeclarationMatch } from './types';
import {
  extractBaseIdentifier,
  extractParentQualifier,
  findNormalizedAnchorRange,
  normalizeSignatureTokens,
  sanitizeLlmSnippet
} from './normalizedTextScanner';

/**
 * Extracts bags of alphanumeric words from a string to compute resilient overlap scores
 * even when the LLM outputs mangled syntax.
 */
function extractWordTokens(text: string): string[] {
  return (text.toLowerCase().match(/[\p{L}_$][\p{L}\p{N}_$]*/gu) ?? []).filter((w) => w.length > 1);
}

export function resolveDeclarationLine(
  document: TextSnapshot,
  targetSymbol: string,
  anchorText?: string
): DeclarationMatch | undefined {
  try {
    const baseId = extractBaseIdentifier(targetSymbol);
    const cleanAnchor = anchorText ? sanitizeLlmSnippet(anchorText) : '';
    const anchorSpan = cleanAnchor
      ? findNormalizedAnchorRange(document, cleanAnchor, 0, document.lineCount - 1)
      : null;

    if (!baseId) {
      if (anchorSpan) {
        return {
          line: anchorSpan.startPos.line,
          candidateCount: 1,
          disambiguatedBy: 'anchor-only-no-symbol',
          matchedSpan: anchorSpan
        };
      }
      return undefined;
    }

    const parentQualifier = extractParentQualifier(targetSymbol);
    const escapedId = baseId.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

    const declRegex = new RegExp(
      `\\b(?:(?:public|private|protected|internal|static|async|virtual|override|abstract|sealed|partial|export|default|function|def|fn|func|class|struct|interface|record|enum)\\b[^;={}()]*\\b)?${escapedId}\\s*(?:<[^>]*>)?\\s*(?:\\(|\\{|:|$)`,
      'i'
    );
    const controlFlowRegex = /^\s*(if|else|for|foreach|while|switch|catch|using|lock|return|new|await|throw|yield)\b/;

    const candidates: number[] = [];
    const looseSubstringMatches: number[] = [];

    for (let i = 0; i < document.lineCount; i++) {
      const trimmed = document.lineAt(i).text.trim();
      if (!trimmed || trimmed.startsWith('//') || trimmed.startsWith('/*') || trimmed.startsWith('*')) {
        continue;
      }

      if (trimmed.toLowerCase().includes(baseId)) {
        looseSubstringMatches.push(i);
      }

      if (controlFlowRegex.test(trimmed)) continue;
      if (trimmed.endsWith(');') && !/\b(abstract|extern|partial|interface)\b/.test(trimmed)) {
        continue;
      }
      if (declRegex.test(trimmed)) {
        candidates.push(i);
      }
    }

    // Safety Net 1: If strict declaration regex found nothing, fall back to anchorSpan or loose identifier match
    if (candidates.length === 0) {
      if (anchorSpan) {
        return {
          line: anchorSpan.startPos.line,
          candidateCount: 1,
          disambiguatedBy: 'anchor-direct-fallback',
          matchedSpan: anchorSpan
        };
      }
      if (looseSubstringMatches.length > 0) {
        return {
          line: looseSubstringMatches[0],
          candidateCount: looseSubstringMatches.length,
          disambiguatedBy: 'loose-substring-fallback'
        };
      }
      return undefined;
    }

    if (candidates.length === 1) {
      return { line: candidates[0], candidateCount: 1, disambiguatedBy: 'unique-symbol' };
    }

    // Disambiguation 1: Anchor matched a specific span in the file
    if (anchorSpan) {
      const anchorLine = anchorSpan.startPos.line;
      const exactCandidate = candidates.find((c) => Math.abs(c - anchorLine) <= 2);
      if (exactCandidate !== undefined) {
        return { line: exactCandidate, candidateCount: candidates.length, disambiguatedBy: 'normalized-anchor-span' };
      }
      const precedingCandidates = candidates.filter((c) => c <= anchorLine);
      if (precedingCandidates.length > 0) {
        return {
          line: precedingCandidates[precedingCandidates.length - 1],
          candidateCount: candidates.length,
          disambiguatedBy: 'enclosing-anchor-scope'
        };
      }
    }

    // Disambiguation 2: Token overlap & parameter scoring (resilient against multi-line garbage anchors)
    const anchorWords = new Set(extractWordTokens(`${targetSymbol} ${cleanAnchor}`));

    let bestLine = candidates[0];
    let bestScore = -1;

    for (const candLine of candidates) {
      let score = 0;
      const multiLineHeader = [
        document.lineAt(candLine).text,
        candLine + 1 < document.lineCount ? document.lineAt(candLine + 1).text : '',
        candLine + 2 < document.lineCount ? document.lineAt(candLine + 2).text : ''
      ].join(' ');

      const headerWords = extractWordTokens(multiLineHeader);
      for (const word of headerWords) {
        if (word !== baseId && anchorWords.has(word)) {
          score += 15; // Boost for every shared parameter type, parameter name, or modifier
        }
      }

      // Check enclosing class qualifier if present
      if (parentQualifier) {
        for (let up = candLine - 1; up >= Math.max(0, candLine - 150); up--) {
          const upText = document.lineAt(up).text.toLowerCase();
          if (new RegExp(`\\b(class|struct|interface|record)\\s+${parentQualifier}\\b`).test(upText)) {
            score += 50;
            break;
          }
        }
      }

      if (score > bestScore) {
        bestScore = score;
        bestLine = candLine;
      }
    }

    return {
      line: bestLine,
      candidateCount: candidates.length,
      disambiguatedBy: bestScore > 0 ? `word-overlap-score(${bestScore})` : 'first-candidate-fallback'
    };
  } catch {
    return undefined;
  }
}