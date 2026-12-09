import * as readline from 'readline';
import { Readable, Writable } from 'stream';
import { LocateMutationPayload } from '../../WonderBuild.Hands/src/ipc/types';
import { locateAndPlan } from '../../WonderBuild.Hands/src/core/locateAndPlan';
import { EditPlan, EditPlanRefusal, PlanMode, verifyEdit } from '../../WonderBuild.Hands/src/core/editPlan';
import { Position, Range, TextSnapshot, EndOfLine } from '../../WonderBuild.Hands/src/core/text';
import { SymbolNode } from '../../WonderBuild.Hands/src/core/symbols';
import { TargetRangeResolution } from '../../WonderBuild.Hands/src/core/locator/types';
import { findNormalizedAnchorRange } from '../../WonderBuild.Hands/src/core/locator/normalizedTextScanner';
import { buildOutline, buildTestOutline, isTestSource } from '../../WonderBuild.Hands/src/core/outline/symbolOutline';
import { extractTscnSkeleton, extractXamlSkeleton } from '../../WonderBuild.Hands/src/core/outline/skeletonExtractors';

/**
 * wb-locator: the Hands core behind a process boundary (docs/wb-locator.md). JSON-RPC 2.0, one message per line, over
 * stdin/stdout; the same framing as the Hands pipe (docs/hands-protocol.md). stdout carries only responses.
 */
export const LOCATOR_PROTOCOL_VERSION = 1;

/** A position or range on the wire: 0-based, as LSP and VS Code count. */
interface WirePosition { line: number; character: number }
interface WireRange { start: WirePosition; end: WirePosition }
interface WireSymbol { name: string; detail?: string; kind: number; range: WireRange; selectionRange?: WireRange; children?: WireSymbol[] }
interface WireDocument { text: string; fileName: string; languageId: string; eol?: EndOfLine; version?: number }

class RpcError extends Error {
  constructor(public readonly code: number, message: string) {
    super(message);
  }
}

function param<T>(value: T | undefined | null, name: string): T {
  if (value === undefined || value === null) throw new RpcError(-32602, `Missing or invalid required parameter: '${name}'`);
  return value;
}

function toRange(r: WireRange): Range {
  return new Range(new Position(r.start.line, r.start.character), new Position(r.end.line, r.end.character));
}

function toSymbols(symbols: WireSymbol[] | null | undefined): SymbolNode[] {
  return (symbols ?? []).map((s) => ({
    name: s.name,
    detail: s.detail ?? '',
    kind: s.kind,
    range: toRange(s.range),
    selectionRange: toRange(s.selectionRange ?? s.range),
    children: toSymbols(s.children)
  }));
}

function toSnapshot(d: WireDocument): TextSnapshot {
  param(d, 'document');
  return new TextSnapshot({
    text: param(d.text, 'document.text'),
    fileName: param(d.fileName, 'document.fileName'),
    languageId: param(d.languageId, 'document.languageId'),
    eol: d.eol,
    version: d.version
  });
}

const wireRange = (r: Range | undefined): WireRange | undefined =>
  r ? { start: { line: r.start.line, character: r.start.character }, end: { line: r.end.line, character: r.end.character } } : undefined;

/** The resolution without the symbol trees it was found in (the caller sent those). */
function summarize(resolution: TargetRangeResolution) {
  return {
    source: resolution.source,
    isDegradedSignatureOnly: resolution.isDegradedSignatureOnly,
    reason: resolution.reason,
    warnings: resolution.warnings ?? [],
    range: wireRange(resolution.range),
    symbolContainerRange: wireRange(resolution.symbolContainerRange),
    symbolKind: resolution.symbolKind,
    symbolName: resolution.documentSymbol?.name,
    resolvedTargetSymbol: resolution.resolvedTargetSymbol,
    preserveMembers: resolution.preserveMembers
  };
}

function wirePlan(plan: EditPlan | EditPlanRefusal) {
  if (!plan.ok) return { ...plan, revealRange: wireRange(plan.revealRange) };
  return {
    ok: true,
    traits: plan.traits,
    resolution: summarize(plan.resolution),
    locatedRange: wireRange(plan.locatedRange),
    editRange: wireRange(plan.editRange),
    text: plan.text,
    nextBaselineText: plan.nextBaselineText ?? null,
    warnings: plan.warnings ?? []
  };
}

type Handler = (params: any) => unknown;

const handlers: Record<string, Handler> = {
  'locator/info': () => ({ name: 'wb-locator', protocolVersion: LOCATOR_PROTOCOL_VERSION }),

  /** Locates the change and plans its edit: the plan, or a refusal with its stage and reason. */
  'locator/locateAndPlan': (p) => {
    const mode = param(p?.mode, 'mode') as PlanMode;
    if (mode !== 'arm' && mode !== 'direct') throw new RpcError(-32602, `mode must be 'arm' or 'direct', got '${mode}'`);
    const result = locateAndPlan({
      document: toSnapshot(p.document),
      symbols: toSymbols(p.symbols),
      payload: param(p.payload, 'payload') as LocateMutationPayload,
      mode,
      symbolProviderKnown: p.symbolProviderKnown
    });
    // The resolution is also sent beside the plan: a plan refused after locating keeps the locator's warnings there.
    return { plan: wirePlan(result.plan), resolution: result.resolution ? summarize(result.resolution) : null };
  },

  /**
   * Finds text in the document as navigation does (editor/navigateAndSelect): line by line, ignoring indentation,
   * blank lines and how the text is wrapped. The first match, or null.
   */
  'locator/findAnchor': (p) => {
    const anchor = param(p?.anchor, 'anchor');
    if (typeof anchor !== 'string' || anchor.trim() === '') throw new RpcError(-32602, `Missing or invalid required parameter: 'anchor'`);
    const span = findNormalizedAnchorRange(toSnapshot(p.document), anchor);
    return { range: span ? wireRange(new Range(span.startPos, span.endPos)) : null };
  },

  /**
   * A file's outline for the symbol map, as VS Code Hands builds it: XAML and Godot scenes from their text, other
   * files from the editor's symbols (C# sources read for attributes, records and tests). No symbols, no outline.
   */
  'locator/outlineFile': (p) => {
    const filePath: string = param(p?.filePath, 'filePath');
    const text: string = typeof p.text === 'string' ? p.text : '';
    const extension = (/\.[^.\\/]+$/.exec(filePath)?.[0] ?? '').toLowerCase();
    if (extension === '.xaml') return { symbols: extractXamlSkeleton(text) };
    if (extension === '.tscn') return { symbols: extractTscnSkeleton(text) };

    const symbols = toSymbols(p.symbols);
    if (symbols.length === 0) return { symbols: [] };
    const lines = extension === '.cs' ? text.split(/\r?\n/) : null;
    return { symbols: lines && isTestSource(lines) ? buildTestOutline(symbols, lines) : buildOutline(symbols, lines) };
  },

  /** Checks an applied plan (as locateAndPlan returned it) against the document before and after the edit. */
  'locator/verifyEdit': (p) => {
    const plan = param(p?.plan, 'plan');
    if (!plan.ok) throw new RpcError(-32602, 'plan must be a plan, not a refusal');
    const corePlan = {
      ...plan,
      resolution: { ...plan.resolution, isDegradedSignatureOnly: Boolean(plan.resolution?.isDegradedSignatureOnly) }
    } as unknown as EditPlan;
    return verifyEdit(
      corePlan,
      param(p.payload, 'payload') as LocateMutationPayload,
      param(p.languageId, 'languageId'),
      { text: param(p.before?.text, 'before.text'), symbols: p.before.symbols ? toSymbols(p.before.symbols) : undefined },
      { text: param(p.after?.text, 'after.text'), symbols: p.after.symbols ? toSymbols(p.after.symbols) : undefined }
    );
  }
};

/** Answers one line; undefined for a notification (no id), which this server ignores. */
export function handleLine(line: string): string | undefined {
  let request: any;
  try {
    // A host writing UTF-8 with a byte-order mark (PowerShell does) puts it before the first line; it is not JSON.
    request = JSON.parse(line.replace(/^﻿/, ''));
  } catch (err: unknown) {
    return JSON.stringify({ jsonrpc: '2.0', id: 'unknown', error: { code: -32700, message: `Parse error: ${(err as Error).message}` } });
  }
  if (request?.id === undefined || request?.id === null) return undefined;

  const handler = handlers[request.method];
  if (!handler) return JSON.stringify({ jsonrpc: '2.0', id: request.id, error: { code: -32601, message: `Method not found: ${request.method}` } });
  try {
    return JSON.stringify({ jsonrpc: '2.0', id: request.id, result: handler(request.params) ?? null });
  } catch (err: unknown) {
    const code = err instanceof RpcError ? err.code : -32603;
    return JSON.stringify({ jsonrpc: '2.0', id: request.id, error: { code, message: err instanceof Error ? err.message : String(err) } });
  }
}

/** Serves requests from input until it ends; resolves then. */
export function serve(input: Readable, output: Writable): Promise<void> {
  const lines = readline.createInterface({ input, crlfDelay: Infinity });
  lines.on('line', (line) => {
    if (!line.trim()) return;
    const response = handleLine(line);
    if (response !== undefined) output.write(response + '\n');
  });
  return new Promise((resolve) => lines.once('close', resolve));
}
