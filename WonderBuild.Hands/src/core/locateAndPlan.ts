import { LocateMutationPayload } from '../ipc/types';
import { TextSnapshot } from './text';
import { SymbolNode } from './symbols';
import { SymbolResolutionResult, TargetRangeResolution } from './locator/types';
import { resolveTargetRange, symbolLookupFor } from './locator/anchorMatcher';
import { matchSymbolInTree } from './locator/symbolMatching';
import { locateSymbolRange } from './locator/symbolLocator';
import { EditPlan, EditPlanRefusal, PlanMode, planEdit } from './editPlan';

/**
 * Everything the core needs to locate a change and plan its edit, with no callback into the editor: the document,
 * the language server's symbols for it (already fetched), and the change. This is the one call an editor that cannot
 * run the core in-process makes (the core never imports vscode, so it also runs under Jint in the .NET Hands), and what the golden files (core/golden) describe.
 */
export interface LocateAndPlanInput {
  document: TextSnapshot;
  /** The document's symbol tree; empty or omitted when the language server returned none. */
  symbols?: SymbolNode[] | null;
  payload: LocateMutationPayload;
  /** 'arm': Arm & Locate (non-strict locating); 'direct': direct apply (strict). See PlanMode. */
  mode: PlanMode;
  /**
   * The language server has returned symbols for this file kind before. An editor whose server is still loading waits
   * for it before calling (VS Code waits up to ~20 s); the core then treats no symbols as "this kind has none".
   */
  symbolProviderKnown?: boolean;
}

export interface LocateAndPlanResult {
  plan: EditPlan | EditPlanRefusal;
  /** How the target was located; absent when locating itself refused. */
  resolution?: TargetRangeResolution;
}

export function locateAndPlan(input: LocateAndPlanInput): LocateAndPlanResult {
  const { document, payload, mode } = input;
  const request = symbolLookupFor(payload, document.fileName);

  let symbolResult: SymbolResolutionResult | undefined;
  if (request) {
    symbolResult = locateSymbolRange(document, request, astResultFrom(document, input.symbols, request), {
      symbolProviderKnown: input.symbolProviderKnown ?? Boolean(input.symbols && input.symbols.length > 0)
    });
  }

  let resolution: TargetRangeResolution;
  try {
    resolution = resolveTargetRange(document, payload, { strict: mode === 'direct' }, symbolResult);
  } catch (err: unknown) {
    return { plan: { ok: false, stage: 'Locator', reason: err instanceof Error ? err.message : String(err) } };
  }
  return { plan: planEdit(document, payload, resolution, mode), resolution };
}

/** The language server's answer for the requested symbol, as the editor's lookup reports it after its retries. */
function astResultFrom(
  document: TextSnapshot,
  symbols: SymbolNode[] | null | undefined,
  request: { targetSymbol: string; anchor?: string; fullSymbolReplacement?: string }
): SymbolResolutionResult {
  if (!symbols || symbols.length === 0) {
    return { source: 'NONE', isDegradedSignatureOnly: false, reason: 'LSP returned 0 document symbols.', noDocumentSymbols: true };
  }
  const match = matchSymbolInTree(document, symbols, request);
  if (match.kind !== 'absent') return match.result;
  return {
    source: 'NONE',
    isDegradedSignatureOnly: false,
    reason: `Symbol '${request.targetSymbol}' not found in AST.`,
    symbolsWithoutTarget: symbols
  };
}
