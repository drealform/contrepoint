import * as fs from 'fs';
import * as path from 'path';
import { LocateMutationPayload } from '../ipc/types';
import { Range, TextSnapshot } from '../core/text';
import { SymbolKind, SymbolNode } from '../core/symbols';
import { PlanMode } from '../core/editPlan';
import { LocateAndPlanInput, LocateAndPlanResult } from '../core/locateAndPlan';

/**
 * Golden files for the core: a document, the language server's symbols, a change
 * and a mode go in; the plan (or the refusal) comes out. Any implementation of the core, in process or behind the
 * wb-locator helper, must produce the expected outcome. Cases live in src/core/golden/*.json, grouped by topic; their
 * "expected" is written by `npm run golden:update` and reviewed like code.
 */
export const GOLDEN_DIR = [
  path.resolve(__dirname, '../../src/core/golden'), // compiled into WonderBuild.Hands/out/test
  path.resolve(__dirname, '../../../../../WonderBuild.Hands/src/core/golden') // compiled into WonderBuild.Locator/dist/WonderBuild.Hands/src/test
].find((dir) => fs.existsSync(dir)) ?? path.resolve(__dirname, '../../src/core/golden');

/** [startLine, startCharacter, endLine, endCharacter], 0-based. */
export type GoldenRange = [number, number, number, number];

export interface GoldenSymbol {
  name: string;
  kind: keyof typeof SymbolKind;
  range: GoldenRange;
  /** The name's range; the whole range when omitted. */
  selection?: GoldenRange;
  children?: GoldenSymbol[];
}

export interface GoldenCase {
  name: string;
  /** The test the case was taken from, or why it exists. */
  from: string;
  mode: PlanMode;
  document: { path: string; language: string; lines: string[]; eol?: '\n' | '\r\n' };
  symbols?: GoldenSymbol[];
  symbolProviderKnown?: boolean;
  payload: {
    action: LocateMutationPayload['action'];
    targetSymbol?: string | null;
    anchor?: string;
    expectedReplacement?: string | null;
    /** The baseline the Brain sends; "document" means the document's own text (nothing changed since). */
    baselineText?: string | 'document' | null;
  };
  expected?: GoldenOutcome;
}

export type GoldenOutcome =
  | {
      ok: true;
      source: string;
      degraded: boolean;
      warnings: string[];
      locatedRange: GoldenRange;
      editRange: GoldenRange;
      text: string;
      nextBaselineText: string | null;
      /** The document after the edit, for reviewing the case. */
      resultLines: string[];
    }
  | { ok: false; stage: string; reason: string };

export interface GoldenFile {
  file: string;
  cases: GoldenCase[];
}

export function loadGoldenFiles(): GoldenFile[] {
  return fs.readdirSync(GOLDEN_DIR)
    .filter((f) => f.endsWith('.json'))
    .sort()
    .map((f) => ({ file: path.join(GOLDEN_DIR, f), cases: JSON.parse(fs.readFileSync(path.join(GOLDEN_DIR, f), 'utf8')) as GoldenCase[] }));
}

export function documentText(c: GoldenCase): string {
  return c.document.lines.join(c.document.eol ?? '\n');
}

export function snapshotFor(c: GoldenCase): TextSnapshot {
  return new TextSnapshot({ text: documentText(c), fileName: c.document.path, languageId: c.document.language, eol: c.document.eol ?? '\n' });
}

export function rangeOf(r: GoldenRange): Range {
  return new Range(r[0], r[1], r[2], r[3]);
}

export function symbolsFor(c: GoldenCase, makeRange: (r: GoldenRange) => any = rangeOf): SymbolNode[] {
  const convert = (s: GoldenSymbol): SymbolNode => ({
    name: s.name,
    detail: '',
    kind: SymbolKind[s.kind],
    range: makeRange(s.range),
    selectionRange: makeRange(s.selection ?? s.range),
    children: (s.children ?? []).map(convert)
  });
  return (c.symbols ?? []).map(convert);
}

export function payloadFor(c: GoldenCase): LocateMutationPayload {
  const baseline = c.payload.baselineText === 'document' ? documentText(c) : c.payload.baselineText;
  return {
    mutationId: `golden-${c.name}`,
    filePath: c.document.path,
    action: c.payload.action,
    targetSymbol: c.payload.targetSymbol ?? null,
    anchor: c.payload.anchor ?? '',
    expectedReplacement: c.payload.expectedReplacement ?? null,
    baselineText: baseline ?? null
  };
}

export function inputFor(c: GoldenCase): LocateAndPlanInput {
  return {
    document: snapshotFor(c),
    symbols: symbolsFor(c),
    payload: payloadFor(c),
    mode: c.mode,
    symbolProviderKnown: c.symbolProviderKnown
  };
}

const asRange = (r: Range): GoldenRange => [r.start.line, r.start.character, r.end.line, r.end.character];

/** The outcome in golden form: what any implementation must reproduce. */
export function outcomeOf(c: GoldenCase, result: LocateAndPlanResult): GoldenOutcome {
  const plan = result.plan;
  if (!plan.ok) return { ok: false, stage: plan.stage, reason: plan.reason };

  const doc = snapshotFor(c);
  const after = doc.getText().slice(0, doc.offsetAt(plan.editRange.start)) + plan.text + doc.getText().slice(doc.offsetAt(plan.editRange.end));
  return {
    ok: true,
    source: plan.resolution.source,
    degraded: plan.resolution.isDegradedSignatureOnly,
    warnings: plan.resolution.warnings ?? [],
    locatedRange: asRange(plan.locatedRange),
    editRange: asRange(plan.editRange),
    text: plan.text,
    nextBaselineText: plan.nextBaselineText ?? null,
    resultLines: after.split(/\r\n|\r|\n/)
  };
}
