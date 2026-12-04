/**
 * Compares the change baseline (the file text a change was generated from, kept by the Brain) with the live editor
 * text, to tell whether the lines a change replaces still hold what the model saw, and to compute the baseline for the
 * file's next change. Lines match exactly after normalizing line endings and the BOM. Whitespace can carry meaning
 * in any file, so a formatter's changes within the target may require regeneration.
 */

/** Above this many cells a changed stretch is not diffed but treated as changed: slower files fail safe. */
const MAX_DIFF_CELLS = 4_000_000;

/** A position in the live text, in editor coordinates. */
export interface LivePosition {
  line: number;
  character: number;
}

/** LF line endings, no UTF-8 BOM. */
export function normalizeText(text: string): string {
  const withoutBom = text.charCodeAt(0) === 0xfeff ? text.slice(1) : text;
  return withoutBom.replace(/\r\n?/g, '\n');
}

export class BaselineComparison {
  private readonly liveLines: string[];
  private readonly baseLines: string[];
  /** The aligned baseline line each live line is, or -1 when the line is new or edited since the baseline. */
  private readonly liveToBase: number[];
  constructor(baselineText: string, liveText: string) {
    this.baseLines = normalizeText(baselineText).split('\n');
    this.liveLines = normalizeText(liveText).split('\n');
    this.liveToBase = new Array(this.liveLines.length).fill(-1);
    for (const [baseLine, liveLine] of matchLines(this.baseLines, this.liveLines)) {
      this.liveToBase[liveLine] = baseLine;
    }
  }

  /** True when every live line from startLine to endLine is unchanged and they are still adjacent in the baseline. */
  public isRangeUnchanged(startLine: number, endLine: number): boolean {
    const last = Math.min(endLine, this.liveLines.length - 1);
    for (let line = Math.max(0, startLine); line <= last; line++) {
      const base = this.liveToBase[line];
      if (base < 0) return false;
      if (line > startLine && base !== this.liveToBase[line - 1] + 1) return false;
    }
    return true;
  }

  /** The live lines from startLine to endLine that differ from the baseline, 1-based for messages. */
  public changedLines(startLine: number, endLine: number): number[] {
    const changed: number[] = [];
    const last = Math.min(endLine, this.liveLines.length - 1);
    for (let line = Math.max(0, startLine); line <= last; line++) {
      if (this.liveToBase[line] < 0) changed.push(line + 1);
    }
    return changed;
  }

  /**
   * The baseline with the edit applied: the live range [start, end) is mapped onto the baseline and replaced. Unchanged
   * lines map exactly; a position on an edited line maps to where that edited stretch starts in the baseline.
   */
  public applyEdit(start: LivePosition, end: LivePosition, replacement: string): string {
    const base = this.baseLines.join('\n');
    const from = this.toBaseOffset(start);
    const to = Math.max(from, this.toBaseOffset(end));
    return base.slice(0, from) + normalizeText(replacement) + base.slice(to);
  }

  private toBaseOffset(pos: LivePosition): number {
    if (pos.line >= this.liveLines.length) return this.baseOffsetOfLine(this.baseLines.length);
    const mapped = this.liveToBase[pos.line];
    if (mapped >= 0) {
      return this.baseOffsetOfLine(mapped) + Math.min(pos.character, this.baseLines[mapped].length);
    }
    let previous = pos.line - 1;
    while (previous >= 0 && this.liveToBase[previous] < 0) previous--;
    return this.baseOffsetOfLine(previous >= 0 ? this.liveToBase[previous] + 1 : 0);
  }

  private baseOffsetOfLine(line: number): number {
    let offset = 0;
    const last = Math.min(line, this.baseLines.length);
    for (let i = 0; i < last; i++) offset += this.baseLines[i].length + 1;
    return line >= this.baseLines.length ? Math.max(0, offset - 1) : offset;
  }
}

/** Pairs of [baseline line, live line] with equal keys, in order (longest common subsequence). */
function matchLines(base: string[], live: string[]): (readonly [number, number])[] {
  const head: (readonly [number, number])[] = [];
  let prefix = 0;
  while (prefix < base.length && prefix < live.length && base[prefix] === live[prefix]) {
    head.push([prefix, prefix]);
    prefix++;
  }
  const tail: (readonly [number, number])[] = [];
  let suffix = 0;
  while (suffix < base.length - prefix && suffix < live.length - prefix
    && base[base.length - 1 - suffix] === live[live.length - 1 - suffix]) {
    tail.push([base.length - 1 - suffix, live.length - 1 - suffix]);
    suffix++;
  }
  tail.reverse();

  const n = base.length - prefix - suffix;
  const m = live.length - prefix - suffix;
  if (n === 0 || m === 0 || (n + 1) * (m + 1) > MAX_DIFF_CELLS) return [...head, ...tail];

  // lcs[i][j]: LCS length of base[prefix+i..] and live[prefix+j..]
  const width = m + 1;
  const lcs = new Uint32Array((n + 1) * width);
  for (let i = n - 1; i >= 0; i--) {
    for (let j = m - 1; j >= 0; j--) {
      lcs[i * width + j] = base[prefix + i] === live[prefix + j]
        ? lcs[(i + 1) * width + j + 1] + 1
        : Math.max(lcs[(i + 1) * width + j], lcs[i * width + j + 1]);
    }
  }
  const middle: (readonly [number, number])[] = [];
  let i = 0;
  let j = 0;
  while (i < n && j < m) {
    if (base[prefix + i] === live[prefix + j]) {
      middle.push([prefix + i, prefix + j]);
      i++;
      j++;
    } else if (lcs[(i + 1) * width + j] >= lcs[i * width + j + 1]) {
      i++;
    } else {
      j++;
    }
  }
  return [...head, ...middle, ...tail];
}
