import './setup';
import { afterEach, describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import {
  languageServerReadiness, selectWarmupFiles, shouldWarmUpOnStartup, STARTUP_WARMUP_MAX_FILES, warmLanguageServers, WarmupDeps,
  warmupExcludeGlob, warmupIncludeGlob
} from '../plugin/startupWarmup';
import { compileGlob } from '../core/glob';
import { MAX_OUTLINE_FILE_BYTES } from '../core/outline/fileKinds';

describe('startup warm-up decision', () => {
  it('by default warms only workspaces where the app has connected before', () => {
    assert.equal(shouldWarmUpOnStartup('auto', true, true), true);
    assert.equal(shouldWarmUpOnStartup('auto', false, true), false);
    assert.equal(shouldWarmUpOnStartup(undefined, true, true), true, 'an unset or unknown value behaves as auto');
    assert.equal(shouldWarmUpOnStartup('bogus', false, true), false);
  });

  it('lets the setting force it on or off', () => {
    assert.equal(shouldWarmUpOnStartup('always', false, true), true);
    assert.equal(shouldWarmUpOnStartup('never', true, true), false);
  });

  it('never warms a window without a workspace folder', () => {
    assert.equal(shouldWarmUpOnStartup('always', true, false), false);
  });
});

describe('startup warm-up files', () => {
  it('are the code files of the outline, without what the outline leaves out', () => {
    const include = compileGlob(warmupIncludeGlob());
    const exclude = compileGlob(warmupExcludeGlob());
    const warmed = (p: string) => include.matches(p) && !exclude.matchesPathOrFolder(p);

    for (const p of ['src/App/A.cs', 'web/main.ts', 'web/View.tsx', 'game/player.gd', 'lib/x.py']) assert.ok(warmed(p), p);
    for (const p of ['src/App/bin/Debug/A.cs', 'src/App/obj/G.cs', 'node_modules/p/i.ts', 'web/x.min.js', 'web/a.test.ts',
      'src/GlobalUsings.cs', 'src/Properties/AssemblyInfo.cs', 'ui/Main.xaml', 'README.md']) {
      assert.ok(!warmed(p), p);
    }
  });

  it('are taken in path order and cut at the outline\'s limit', () => {
    const files = ['C:/w/b/Z.cs', 'C:/w/A.cs', 'C:\\w\\b\\a.cs'].map((p) => ({ fsPath: p }));
    assert.deepEqual(selectWarmupFiles(files).map((f) => f.fsPath), ['C:/w/A.cs', 'C:\\w\\b\\a.cs', 'C:/w/b/Z.cs']);
    assert.deepEqual(selectWarmupFiles(files, 2).map((f) => f.fsPath), ['C:/w/A.cs', 'C:\\w\\b\\a.cs']);
    assert.equal(STARTUP_WARMUP_MAX_FILES, 3000);
  });
});

describe('startup warm-up run', () => {
  const capMs = languageServerReadiness.capMs;
  afterEach(() => { languageServerReadiness.capMs = capMs; });

  function depsFor(paths: string[], answer: (fsPath: string, call: number) => unknown[] | undefined, sizes: Record<string, number> = {}) {
    const asked: string[] = [];
    let inFlight = 0;
    let maxInFlight = 0;
    const logged: string[] = [];
    const deps: WarmupDeps = {
      findFiles: async () => paths.map((p) => vscode.Uri.file(p)),
      sizeOf: async (p) => sizes[p] ?? 10,
      documentSymbols: async (uri) => {
        asked.push(uri.fsPath);
        inFlight++;
        maxInFlight = Math.max(maxInFlight, inFlight);
        await new Promise((resolve) => setImmediate(resolve));
        inFlight--;
        return answer(uri.fsPath, asked.length);
      },
      delay: async () => {},
      log: (m) => logged.push(m)
    };
    return { deps, asked, logged, maxInFlight: () => maxInFlight };
  }

  it('asks every code file for symbols, a few at a time, skipping files larger than the outline takes', async () => {
    const paths = Array.from({ length: 12 }, (_, i) => `/w/src/F${String(i).padStart(2, '0')}.cs`);
    const run = depsFor([...paths, '/w/src/Huge.cs'], () => [{}], { '/w/src/Huge.cs': MAX_OUTLINE_FILE_BYTES + 1 });

    const result = await warmLanguageServers(run.deps, 4).done;

    assert.equal(result.asked, 12);
    assert.equal(result.withSymbols, 12);
    assert.ok(!run.asked.includes('/w/src/Huge.cs'));
    assert.ok(run.maxInFlight() <= 4, `at most 4 at once, saw ${run.maxInFlight()}`);
    for (const p of paths) assert.ok(run.asked.includes(p), p);
  });

  it('waits for a cold language server before asking for every file', async () => {
    const paths = ['/w/A.cs', '/w/B.cs', '/w/C.cs', '/w/D.cs'];
    // Empty for the first 6 calls (two rounds of the 3 probe files), then symbols.
    const run = depsFor(paths, (_p, call) => (call > 6 ? [{}] : []));

    const result = await warmLanguageServers(run.deps, 2).done;

    assert.deepEqual(run.asked.slice(0, 6), ['/w/A.cs', '/w/B.cs', '/w/C.cs', '/w/A.cs', '/w/B.cs', '/w/C.cs']);
    assert.equal(result.asked, 4);
    assert.equal(result.withSymbols, 4);
  });

  it('warms anyway when the language server stays silent past the cap', async () => {
    languageServerReadiness.capMs = 0;
    const run = depsFor(['/w/A.cs', '/w/B.ts'], () => []);

    const result = await warmLanguageServers(run.deps, 4).done;

    assert.equal(result.asked, 2);
    assert.equal(result.withSymbols, 0);
    assert.ok(run.logged.some((m) => m.includes('no symbols within')));
  });

  it('stops when cancelled, and never throws on a failing provider or file search', async () => {
    const run = depsFor(Array.from({ length: 50 }, (_, i) => `/w/F${i}.py`), () => { throw new Error('provider failed'); });
    const handle = warmLanguageServers(run.deps, 1);
    handle.cancel();
    const result = await handle.done;
    assert.ok(result.cancelled);
    assert.ok(result.asked < 50);

    const failing = depsFor([], () => []);
    failing.deps.findFiles = async () => { throw new Error('no git'); };
    const failed = await warmLanguageServers(failing.deps).done;
    assert.equal(failed.asked, 0);
    assert.ok(failing.logged.some((m) => m.includes('no git')));
  });
});
