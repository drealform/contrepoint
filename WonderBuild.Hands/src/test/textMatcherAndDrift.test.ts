import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { isSemanticMatch } from '../core/textMatcher';
import { assertFileUnchanged, assertNoDrift } from '../core/driftValidator';
import { BaselineComparison } from '../core/baselineDiff';
import { createMockSnapshot } from './mockDocument';

describe('textMatcher (isSemanticMatch)', () => {
  const cases: [name: string, actual: string, expected: string, match: boolean][] = [
    ['tabs vs spaces from auto-formatting', '\t\tconst result = true;\n\t\treturn result;', '    const result = true;\n    return result;', true],
    ['CRLF vs LF', 'line1\r\nline2', 'line1\nline2', true],
    ['extra or missing indentation', '        const x = 10;', '  const x = 10;', true],
    ['different code tokens', 'const value = 1;', 'const value = 2;', false],
    ['whitespace-only inputs', '   ', '   ', false],
    ['empty inputs', '', '', false]
  ];

  it('matches on code tokens only, ignoring whitespace, and never matches empty text', () => {
    for (const [name, actual, expected, match] of cases) {
      assert.equal(isSemanticMatch(actual, expected), match, name);
    }
  });
});

describe('driftValidator (assertNoDrift)', () => {
  const baseline = 'class A {\n  first() {\n    return 1;\n  }\n\n  second() {\n    return 2;\n  }\n}';
  const replaceSecond = (baselineText?: string | null) => ({ action: 'ReplaceSymbol', targetSymbol: 'second', baselineText });
  const secondRange = new vscode.Range(5, 0, 7, 3);

  it('skips inserts and whole-file actions, and changes that carry no baseline', () => {
    const doc = createMockSnapshot('const x = 1;');
    const range = new vscode.Range(0, 0, 0, 12);
    for (const action of ['InsertBefore', 'CreateFile', 'DeleteFile']) {
      assert.doesNotThrow(() => assertNoDrift(doc, range, { action, baselineText: 'other' }), action);
    }
    assert.doesNotThrow(() => assertNoDrift(doc, range, { action: 'ReplaceBlock', baselineText: null }));
  });

  it('passes when the target lines read as in the baseline, whatever changed elsewhere or in line endings', () => {
    const live = baseline.replace('return 1;', 'return 100;\n    // edited by the user').split('\n').join('\r\n');
    const doc = createMockSnapshot(live.split('\r\n').join('\n'));
    const range = new vscode.Range(6, 0, 8, 3);
    assert.doesNotThrow(() => assertNoDrift(doc, range, replaceSecond(baseline.split('\n').join('\r\n'))));
  });

  it('refuses when a target line was edited, naming the line', () => {
    const doc = createMockSnapshot(baseline.replace('return 2;', 'return 22;'));
    assert.throws(() => assertNoDrift(doc, secondRange, replaceSecond(baseline)), /Conflict: 'second' was edited .*line 7/);
  });

  it('refuses when lines were inserted inside the target', () => {
    const doc = createMockSnapshot(baseline.replace('    return 2;', '    log();\n    return 2;'));
    assert.throws(() => assertNoDrift(doc, new vscode.Range(5, 0, 8, 3), replaceSecond(baseline)), /Conflict/);
  });

  it('refuses an edited one-liner even when the same text exists elsewhere in the baseline', () => {
    // The old containment check passed this: "return 1;" also appears in first().
    const doc = createMockSnapshot(baseline.replace('return 2;', 'return 1;'));
    assert.throws(() => assertNoDrift(doc, new vscode.Range(6, 0, 6, 13), { action: 'ReplaceBlock', baselineText: baseline }), /Conflict/);
  });

  it('does not count the line a whole-line range ends on at column 0', () => {
    const doc = createMockSnapshot(baseline.replace('class A {', 'class B {'));
    assert.doesNotThrow(() => assertNoDrift(doc, new vscode.Range(1, 0, 4, 0), { action: 'DeleteSymbol', baselineText: baseline }));
    assert.throws(() => assertNoDrift(doc, new vscode.Range(0, 0, 2, 0), { action: 'DeleteSymbol', baselineText: baseline }), /Conflict/);
  });
});

describe('driftValidator (assertFileUnchanged)', () => {
  it('normalizes the BOM and line endings and preserves the presence of a final newline', () => {
    assert.doesNotThrow(() => assertFileUnchanged('\uFEFFa\r\nb\r\n', { action: 'DeleteFile', baselineText: 'a\nb\n' }, 'f.ts'));
    assert.throws(() => assertFileUnchanged('a\nb\n', { action: 'DeleteFile', baselineText: 'a\nb' }, 'f.ts'), /Conflict/);
    assert.throws(() => assertFileUnchanged('a\nb2', { action: 'DeleteFile', baselineText: 'a\nb' }, 'f.ts'), /Conflict: 'f.ts'/);
    assert.doesNotThrow(() => assertFileUnchanged('anything', { action: 'DeleteFile' }, 'f.ts'));
  });
});

describe('BaselineComparison (next baseline)', () => {
  const baseline = 'a\nb\nc\nd';

  it('applies an edit on unchanged lines exactly, keeping user edits elsewhere out of the baseline', () => {
    const live = 'USER\na\nb\nc\nd';
    const next = new BaselineComparison(baseline, live).applyEdit({ line: 2, character: 0 }, { line: 3, character: 1 }, 'B\nC');
    assert.equal(next, 'a\nB\nC\nd');
  });

  it('places an insert on a changed line where that changed stretch starts in the baseline', () => {
    const live = 'a\nX\nc\nd';
    const next = new BaselineComparison(baseline, live).applyEdit({ line: 1, character: 0 }, { line: 1, character: 0 }, 'new\n');
    assert.equal(next, 'a\nnew\nb\nc\nd');
  });

  it('treats a file too large to diff as changed in its middle, so checks fail safe', () => {
    const big = Array.from({ length: 3000 }, (_, i) => `line ${i}`);
    const live = [...big];
    live[0] = 'changed first';
    live[2999] = 'changed last';
    const comparison = new BaselineComparison(big.join('\n'), live.join('\n'));
    assert.equal(comparison.isRangeUnchanged(1500, 1500), false);
  });
});
