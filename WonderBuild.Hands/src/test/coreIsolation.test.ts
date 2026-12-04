import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as path from 'path';
import { builtinModules } from 'module';
import { Position, Range, TextSnapshot } from '../core/text';

const CORE_DIR = path.resolve(__dirname, '../../src/core');

/** Imports a core file may have: other core files, the generated IPC contracts, and Node built-ins. */
function isAllowedImport(fromFile: string, specifier: string): boolean {
  if (builtinModules.includes(specifier) || specifier.startsWith('node:')) return true;
  if (!specifier.startsWith('.')) return false;
  const target = path.resolve(path.dirname(fromFile), specifier);
  const ipcTypes = path.resolve(CORE_DIR, '../ipc');
  return target.startsWith(CORE_DIR + path.sep) || target === path.join(ipcTypes, 'types') || target === path.join(ipcTypes, 'types.generated');
}

function coreFiles(dir: string): string[] {
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const full = path.join(dir, entry.name);
    return entry.isDirectory() ? coreFiles(full) : entry.name.endsWith('.ts') ? [full] : [];
  });
}

describe('core isolation', () => {
  it('no core file imports vscode or anything outside the core', () => {
    const files = coreFiles(CORE_DIR);
    assert.ok(files.length > 0, `no core files found under ${CORE_DIR}`);

    const violations: string[] = [];
    const importPattern = /(?:import|export)\s[^'"]*?from\s+['"]([^'"]+)['"]|require\(\s*['"]([^'"]+)['"]\s*\)|import\(\s*['"]([^'"]+)['"]\s*\)/g;
    for (const file of files) {
      const source = fs.readFileSync(file, 'utf8');
      for (const match of source.matchAll(importPattern)) {
        const specifier = match[1] ?? match[2] ?? match[3];
        if (!isAllowedImport(file, specifier)) violations.push(`${path.relative(CORE_DIR, file)} imports '${specifier}'`);
      }
    }
    assert.deepEqual(violations, []);
  });
});

describe('TextSnapshot follows VS Code document semantics', () => {
  it('splits lines at CRLF, LF and lone CR, and counts the line ending in offsets', () => {
    const doc = new TextSnapshot({ text: 'ab\r\ncd\ref\ngh', fileName: '/a.cs', languageId: 'csharp' });
    assert.equal(doc.lineCount, 4);
    assert.deepEqual([0, 1, 2, 3].map((l) => doc.lineAt(l).text), ['ab', 'cd', 'ef', 'gh']);
    assert.equal(doc.eol, '\r\n');
    assert.equal(doc.offsetAt(new Position(1, 0)), 4);
    assert.equal(doc.offsetAt(new Position(2, 1)), 8);
    assert.deepEqual(doc.positionAt(8), new Position(2, 1));
    assert.equal(doc.getText(new Range(0, 1, 1, 1)), 'b\r\nc');
  });

  it('keeps a trailing empty line and returns the text unchanged', () => {
    const text = 'x\n';
    const doc = new TextSnapshot({ text, fileName: '/a.ts', languageId: 'typescript' });
    assert.equal(doc.lineCount, 2);
    assert.equal(doc.lineAt(1).text, '');
    assert.equal(doc.getText(), text);
  });

  it('clamps positions and ranges past the end instead of throwing', () => {
    const doc = new TextSnapshot({ text: 'one\ntwo', fileName: '/a.ts', languageId: 'typescript' });
    assert.deepEqual(doc.validatePosition(new Position(9, 9)), new Position(1, 3));
    assert.deepEqual(doc.validatePosition(new Position(0, 99)), new Position(0, 3));
    assert.deepEqual(doc.validatePosition(new Position(-1, 2)), new Position(0, 0));
    assert.equal(doc.getText(new Range(0, 1, 5, 0)), 'ne\ntwo');
    assert.deepEqual(doc.positionAt(999), new Position(1, 3));
    assert.deepEqual(doc.positionAt(-4), new Position(0, 0));
  });

  it('throws for a line outside the document, like VS Code', () => {
    const doc = new TextSnapshot({ text: 'a', fileName: '/a.ts', languageId: 'typescript' });
    assert.throws(() => doc.lineAt(1));
    assert.throws(() => doc.lineAt(-1));
  });

  it('reports a line range ending at its last character and the first non-blank column', () => {
    const doc = new TextSnapshot({ text: '  hi\n   ', fileName: '/a.ts', languageId: 'typescript' });
    const line = doc.lineAt(0);
    assert.deepEqual(line.range, new Range(0, 0, 0, 4));
    assert.equal(line.firstNonWhitespaceCharacterIndex, 2);
    assert.equal(line.isEmptyOrWhitespace, false);
    assert.equal(doc.lineAt(1).isEmptyOrWhitespace, true);
  });

  it('orders a reversed range start before end', () => {
    const range = new Range(new Position(2, 0), new Position(1, 5));
    assert.deepEqual(range.start, new Position(1, 5));
    assert.deepEqual(range.end, new Position(2, 0));
  });
});
