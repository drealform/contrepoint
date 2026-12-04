import './setup';
import { describe, it, before, after } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { locateAndPlan } from '../core/locateAndPlan';
import { planEdit } from '../core/editPlan';
import { locateInDocument } from '../locator/vscodeLocator';
import { languageServerWait } from '../locator/symbolProviderRegistry';
import { createMockDocument } from './mockDocument';
import { stubDocumentSymbols } from './stubs';
import { documentText, GoldenCase, inputFor, loadGoldenFiles, outcomeOf, payloadFor, symbolsFor } from './goldenCases';

/**
 * The golden files (src/core/golden) hold for both ways into the core: locateAndPlan, which an editor without the core
 * in process calls with the symbols it fetched, and VS Code's own path (language-server lookup with retries, then the
 * core). Update them with `npm run golden:update` and review the diff.
 */
const files = loadGoldenFiles();

describe('golden files: locateAndPlan (any editor)', () => {
  for (const { file, cases } of files) {
    for (const c of cases) {
      it(`${file.split(/[\\/]/).pop()}: ${c.name}`, () => {
        assert.ok(c.expected, `${c.name} has no expected outcome: run npm run golden:update`);
        assert.deepEqual(outcomeOf(c, locateAndPlan(inputFor(c))), c.expected);
      });
    }
  }
});

describe('golden files: VS Code path (language-server lookup, then the core)', () => {
  // The language server is answered at once; a known kind with no symbols would otherwise wait ~20 s.
  const savedDelays = languageServerWait.delaysMs;
  before(() => { languageServerWait.delaysMs = []; });
  after(() => { languageServerWait.delaysMs = savedDelays; });

  for (const { file, cases } of files) {
    for (const c of cases) {
      // The mock document normalizes line endings; CRLF is covered by the core path above.
      const skip = c.document.eol === '\r\n' ? 'the VS Code mock document is LF only' : false;
      it(`${file.split(/[\\/]/).pop()}: ${c.name}`, { skip }, async () => {
        assert.deepEqual(await viaVsCode(c), c.expected);
      });
    }
  }
});

async function viaVsCode(c: GoldenCase) {
  const document = createMockDocument(documentText(c), c.document.path, c.document.language);
  stubDocumentSymbols(symbolsFor(c, (r) => new vscode.Range(r[0], r[1], r[2], r[3])));

  const payload = payloadFor(c);
  try {
    const { snapshot, resolution } = await locateInDocument(document, payload, { strict: c.mode === 'direct' });
    return outcomeOf(c, { plan: planEdit(snapshot, payload, resolution, c.mode), resolution });
  } catch (err: unknown) {
    return outcomeOf(c, { plan: { ok: false, stage: 'Locator', reason: err instanceof Error ? err.message : String(err) } });
  }
}
