import { describe, it, before, after } from 'node:test';
import * as assert from 'node:assert/strict';
import { ChildProcessWithoutNullStreams, spawn } from 'child_process';
import * as path from 'path';
import * as readline from 'readline';
import {
  documentText, GoldenCase, loadGoldenFiles, outcomeOf, payloadFor, symbolsFor
} from '../../WonderBuild.Hands/src/test/goldenCases';

/**
 * The bundled helper (dist/wb-locator.js), spawned as an editor would spawn it, gives every golden case the outcome
 * the in-process core gives (WonderBuild.Hands/src/core/golden).
 */
const HELPER = path.resolve(__dirname, '../../wb-locator.js');

/** The command that starts the helper: the bundle under this Node, or the single executable given in WB_LOCATOR_EXE. */
const HELPER_COMMAND: [string, string[]] = process.env.WB_LOCATOR_EXE
  ? [path.resolve(process.env.WB_LOCATOR_EXE), []]
  : [process.execPath, [HELPER]];

class Helper {
  private readonly process: ChildProcessWithoutNullStreams;
  private readonly pending = new Map<string, (message: any) => void>();
  private nextId = 1;

  constructor() {
    this.process = spawn(HELPER_COMMAND[0], HELPER_COMMAND[1], { stdio: ['pipe', 'pipe', 'pipe'] });
    readline.createInterface({ input: this.process.stdout }).on('line', (line) => {
      const message = JSON.parse(line);
      this.pending.get(String(message.id))?.(message);
      this.pending.delete(String(message.id));
    });
  }

  call(method: string, params?: unknown): Promise<any> {
    const id = String(this.nextId++);
    return new Promise((resolve) => {
      this.pending.set(id, resolve);
      this.process.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    });
  }

  sendRaw(line: string): void {
    this.process.stdin.write(line + '\n');
  }

  stop(): Promise<number | null> {
    return new Promise((resolve) => {
      this.process.once('exit', (code) => resolve(code));
      this.process.stdin.end();
    });
  }
}

const wire = (r: [number, number, number, number]) => ({ start: { line: r[0], character: r[1] }, end: { line: r[2], character: r[3] } });

function locateParams(c: GoldenCase) {
  return {
    document: { text: documentText(c), fileName: c.document.path, languageId: c.document.language, eol: c.document.eol },
    symbols: symbolsFor(c, wire),
    payload: payloadFor(c),
    mode: c.mode,
    symbolProviderKnown: c.symbolProviderKnown
  };
}

describe('wb-locator helper process', () => {
  let helper: Helper;
  before(() => { helper = new Helper(); });
  after(async () => { await helper.stop(); });

  it('says what it is', async () => {
    const info = await helper.call('locator/info');
    assert.deepEqual(info.result, { name: 'wb-locator', protocolVersion: 1 });
  });

  for (const { file, cases } of loadGoldenFiles()) {
    for (const c of cases) {
      it(`golden ${path.basename(file)}: ${c.name}`, async () => {
        const response = await helper.call('locator/locateAndPlan', locateParams(c));
        assert.equal(response.error, undefined, JSON.stringify(response.error));
        assert.deepEqual(outcomeOf(c, { plan: response.result.plan }), c.expected);
      });
    }
  }

  it('verifies an applied plan, and rejects an edit that unbalances braces', async () => {
    const c = loadGoldenFiles().flatMap((f) => f.cases).find((x) => x.name === 'same-name-overload-picked-by-anchor')!;
    const plan = (await helper.call('locator/locateAndPlan', locateParams(c))).result.plan;
    const before = documentText(c);
    const lines = before.split('\n');
    const applied = [...lines.slice(0, plan.editRange.start.line), plan.text, ...lines.slice(plan.editRange.end.line + 1)].join('\n');
    const symbols = symbolsFor(c, wire);
    const verify = (after: string) => helper.call('locator/verifyEdit', {
      plan, payload: payloadFor(c), languageId: c.document.language, before: { text: before, symbols }, after: { text: after, symbols }
    });

    assert.deepEqual((await verify(applied)).result, { valid: true });
    const broken = (await verify(applied.replace('Log(label); }', 'Log(label);'))).result;
    assert.equal(broken.valid, false);
    assert.equal(broken.failureStage, 'SyntaxBalance');
  });

  it('finds an anchor as navigation does, ignoring indentation and spacing', async () => {
    const document = { text: 'function total() {\n  let sum = 0;\n      return sum;\n}', fileName: 'totals.ts', languageId: 'typescript' };

    const found = await helper.call('locator/findAnchor', { document, anchor: 'return   sum;' });
    assert.equal(found.error, undefined, JSON.stringify(found.error));
    assert.equal(found.result.range.start.line, 2);

    const missing = await helper.call('locator/findAnchor', { document, anchor: 'return total;' });
    assert.equal(missing.result.range, null);
    assert.equal((await helper.call('locator/findAnchor', { document, anchor: '  ' })).error.code, -32602);
  });

  it('outlines a C# file from its symbols, and a XAML file from its text', async () => {
    const text = 'public class Box : Shape\n{\n    private int _hidden;\n    public int Size { get; }\n}\n';
    const symbols = [{
      name: 'Box', kind: 4, range: wire([0, 0, 4, 1]), selectionRange: wire([0, 13, 0, 16]),
      children: [
        { name: '_hidden : int', kind: 7, range: wire([2, 4, 2, 24]), selectionRange: wire([2, 16, 2, 23]) },
        { name: 'Size : int', kind: 6, range: wire([3, 4, 3, 28]), selectionRange: wire([3, 15, 3, 19]) }
      ]
    }];

    const outline = await helper.call('locator/outlineFile', { filePath: 'C:/src/Box.cs', text, symbols });
    assert.equal(outline.error, undefined, JSON.stringify(outline.error));
    assert.deepEqual(outline.result.symbols, [{
      name: 'Box : Shape', kind: 'class', startLine: 1, endLine: 5,
      children: [{ name: 'Size : int', kind: 'property', startLine: 4, endLine: 4 }]
    }]);

    const xaml = await helper.call('locator/outlineFile', { filePath: 'C:/src/Main.xaml', text: '<Window x:Class="App.Main">\n  <Button x:Name="Ok" />\n</Window>\n' });
    assert.ok(xaml.result.symbols.length > 0);
    assert.deepEqual((await helper.call('locator/outlineFile', { filePath: 'C:/src/a.ts', text: 'x' })).result.symbols, []);
  });

  it('answers protocol errors as the Hands pipe does, and keeps serving', async () => {
    assert.equal((await helper.call('locator/nope')).error.code, -32601);
    assert.equal((await helper.call('locator/locateAndPlan', { mode: 'direct' })).error.code, -32602);
    assert.equal((await helper.call('locator/locateAndPlan', { ...locateParams(loadGoldenFiles()[0].cases[0]), mode: 'sideways' })).error.code, -32602);
    helper.sendRaw('not json');
    assert.deepEqual((await helper.call('locator/info')).result.name, 'wb-locator');
  });

  it('reads a line that starts with a UTF-8 byte-order mark, as PowerShell writes it', async () => {
    const answered = new Promise<any>((resolve) => helper['pending'].set('bom', resolve));
    helper.sendRaw('﻿{"jsonrpc":"2.0","id":"bom","method":"locator/info"}');
    assert.equal((await answered).result.name, 'wb-locator');
  });
});
