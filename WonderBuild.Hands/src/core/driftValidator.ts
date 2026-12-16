import { Range, TextSnapshot } from './text';
import { traitsOf } from './mutationActions';
import { BaselineComparison, normalizeText } from './baselineDiff';

/** What the conflict check needs from a change: its action and target, and the baseline the Brain sent. */
export interface DriftCheckedChange {
  action: string;
  targetSymbol?: string | null;
  baselineText?: string | null;
}

/** The lines a range covers: a range ending at column 0 of a later line does not cover that line. */
export function coveredLines(range: Range): { first: number; last: number } {
  const last = range.end.character === 0 && range.end.line > range.start.line ? range.end.line - 1 : range.end.line;
  return { first: range.start.line, last };
}

/**
 * Refuses a change whose target lines were edited after the change was generated: every line it replaces or deletes
 * must still read as in the baseline. Inserts remove nothing and are not checked; whole-file actions are checked by
 * assertFileUnchanged. Without a baseline there is nothing to compare, so the caller decides (see hasBaseline).
 */
export function assertNoDrift(document: TextSnapshot, targetRange: Range, change: DriftCheckedChange): void {
  const traits = traitsOf(change.action);
  if (traits.isInsert || traits.action === 'CreateFile' || traits.action === 'DeleteFile') return;
  if (!hasBaseline(change)) return;

  if (traits.action === 'ReplaceFile') {
    assertFileUnchanged(document.getText(), change, document.fileName);
    return;
  }
  const comparison = new BaselineComparison(change.baselineText!, document.getText());
  const { first, last } = coveredLines(targetRange);
  if (!comparison.isRangeUnchanged(first, last)) {
    const changed = comparison.changedLines(first, last);
    const where = changed.length > 0 ? ` (line ${changed.slice(0, 5).join(', ')}${changed.length > 5 ? ', ...' : ''})` : '';
    throw new Error(
      `Conflict: '${change.targetSymbol || 'the target code'}' was edited after this change was generated${where}. ` +
      'Applying it would overwrite those edits. Regenerate it from the current code, or revise the task: its plan ' +
      'was made from the old code.');
  }
}

/** Refuses deleting or overwriting a whole file whose text differs from its baseline. */
export function assertFileUnchanged(liveText: string, change: DriftCheckedChange, fileName: string): void {
  if (!hasBaseline(change)) return;
  if (normalizeText(change.baselineText!) !== normalizeText(liveText)) {
    throw new Error(`Conflict: '${fileName}' was edited after this change was generated; it is left as it is.`);
  }
}

export function hasBaseline(change: DriftCheckedChange): boolean {
  return typeof change.baselineText === 'string';
}
