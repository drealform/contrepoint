import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { extractInheritance, extractRecordParameters, OutlineSourceSymbol } from '../core/outline/symbolOutline';

/** A class or record symbol declared on line 0. */
function declared(name: string, endLine = 0): OutlineSourceSymbol {
  return { name, kind: 4, range: { start: { line: 0 }, end: { line: endLine } }, selectionRange: { start: { line: 0 } } };
}

describe('outline header parsing', () => {
  it('does not read a colon inside a comment as a base list', () => {
    const bases = extractInheritance(declared('Ledger'), ['public class Ledger // Note: keeps entries', '{', '}']);
    assert.ok(!bases, `expected no base list, got "${bases}"`);
  });

  it('reads the base list when an attribute with a named argument precedes the type on the same line', () => {
    const bases = extractInheritance(declared('Box'), ['[Display(Name: "box")] public class Box<T> : Base<T>, IThing', '{', '}']) ?? '';
    assert.ok(bases.includes('Base<T>'), bases);
    assert.ok(bases.includes('IThing'), bases);
  });

  it('reads every record parameter when a parameter line holds a tuple type', () => {
    const lines = [
      'public record Item(',
      '    (int X, int Y) Pos,',
      '    string Name);'
    ];
    const names = extractRecordParameters(declared('Item', 2), lines).map(p => p.name);
    assert.ok(names.some(n => n.includes('Pos')), JSON.stringify(names));
    assert.ok(names.some(n => n.includes('Name')), JSON.stringify(names));
  });
});
