import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { findSymbolsByName, matchSymbolInTree } from '../core/locator/symbolMatching';
import { SymbolKind, SymbolNode } from '../core/symbols';
import { Position, Range, TextSnapshot } from '../core/text';

const lines = (from: number, to: number) => new Range(new Position(from, 0), new Position(to, 1));
const sym = (name: string, kind: number, from: number, to: number, ...children: SymbolNode[]): SymbolNode =>
  ({ name, kind, range: lines(from, to), selectionRange: lines(from, from), children });

// One file holding the interface and two of its implementations (CoreHaven/HavenEffects.cs).
const tree: SymbolNode[] = [
  sym('CoreHaven', SymbolKind.Namespace, 0, 40,
    sym('IHavenEffect', SymbolKind.Interface, 1, 4,
      sym('Apply(HavenState, float)', SymbolKind.Method, 3, 3)),
    sym('StormEffect', SymbolKind.Class, 6, 15,
      sym('Apply(HavenState, float)', SymbolKind.Method, 8, 14)),
    sym('SafetyEffect', SymbolKind.Class, 17, 30,
      sym('SafetyEffect()', SymbolKind.Constructor, 18, 18),
      sym('Apply(HavenState, float)', SymbolKind.Method, 20, 29)))
];

describe('findSymbolsByName', () => {
  it('a qualified name keeps only the member of the named type, not the interface declaring it', () => {
    const found = findSymbolsByName(tree, 'SafetyEffect.Apply');
    assert.deepEqual(found.map((s) => s.range.start.line), [20]);
  });

  it('a bare name keeps every match, the interface first', () => {
    assert.deepEqual(findSymbolsByName(tree, 'Apply').map((s) => s.range.start.line), [3, 8, 20]);
  });

  it('a qualifier no parent carries (a namespace, a misspelling) keeps every match', () => {
    assert.equal(findSymbolsByName(tree, 'CoreHaven.Apply').length, 3);
    assert.equal(findSymbolsByName(tree, 'SaftyEffect.Apply').length, 3);
  });

  it('a type and its constructor stay together for the size rule', () => {
    assert.deepEqual(findSymbolsByName(tree, 'SafetyEffect.SafetyEffect').map((s) => s.kind), [SymbolKind.Class, SymbolKind.Constructor]);
    // Qualified by its namespace, the type still keeps its constructor beside it.
    assert.deepEqual(findSymbolsByName(tree, 'CoreHaven.SafetyEffect').map((s) => s.kind), [SymbolKind.Class, SymbolKind.Constructor]);
  });

  it('an explicit interface implementation counts as in the interface', () => {
    const withExplicit: SymbolNode[] = [
      sym('IHavenEffect', SymbolKind.Interface, 0, 3, sym('Apply(HavenState)', SymbolKind.Method, 1, 1)),
      sym('QuietEffect', SymbolKind.Class, 5, 12, sym('IHavenEffect.Apply(HavenState)', SymbolKind.Method, 6, 11))
    ];
    assert.deepEqual(findSymbolsByName(withExplicit, 'IHavenEffect.Apply').map((s) => s.range.start.line), [1, 6]);
  });
});

describe('matchSymbolInTree: the qualified name against the anchor', () => {
  const code = [
    'interface IHavenEffect',                                // 0
    '{',                                                     // 1
    '    List<YieldPayload> Apply(HavenState state);',       // 2
    '}',                                                     // 3
    'class StormEffect : IHavenEffect',                      // 4
    '{',                                                     // 5
    '    public List<YieldPayload> Apply(HavenState state)', // 6
    '    {',                                                 // 7
    '        state.AddStorm();',                             // 8
    '        return new();',                                 // 9
    '    }',                                                 // 10
    '}',                                                     // 11
    'class SafetyEffect : IHavenEffect',                     // 12
    '{',                                                     // 13
    '    public List<YieldPayload> Apply(HavenState state)', // 14
    '    {',                                                 // 15
    '        state.AddSafety();',                            // 16
    '        return new();',                                 // 17
    '    }',                                                 // 18
    '}'                                                      // 19
  ].join('\n');
  const document = new TextSnapshot({ text: code, fileName: 'HavenEffects.cs', languageId: 'csharp' });
  const span = (from: number, to: number) => new Range(new Position(from, 0), new Position(to, document.lineAt(to).text.length));
  const node = (name: string, kind: number, from: number, to: number, ...children: SymbolNode[]): SymbolNode =>
    ({ name, kind, range: span(from, to), selectionRange: span(from, from), children });
  const symbols = [
    node('IHavenEffect', SymbolKind.Interface, 0, 3, node('Apply(HavenState)', SymbolKind.Method, 2, 2)),
    node('StormEffect', SymbolKind.Class, 4, 11, node('Apply(HavenState)', SymbolKind.Method, 6, 10)),
    node('SafetyEffect', SymbolKind.Class, 12, 19, node('Apply(HavenState)', SymbolKind.Method, 14, 18))
  ];
  const located = (targetSymbol: string, anchor: string) => {
    const match = matchSymbolInTree(document, symbols, { targetSymbol, anchor, fullSymbolReplacement: 'x' });
    assert.equal(match.kind, 'found');
    return match.kind === 'found' ? match.result : undefined!;
  };

  it('a repeated anchor: the named class is located, with no warning', () => {
    const result = located('SafetyEffect.Apply', 'public List<YieldPayload> Apply(HavenState state)');
    assert.equal(result.range?.start.line, 14);
    assert.equal(result.anchorInOtherSymbol, undefined);
  });

  it('an anchor only in another class: the name still wins, and that class is reported', () => {
    const result = located('SafetyEffect.Apply', 'state.AddStorm();');
    assert.equal(result.range?.start.line, 14);
    assert.equal(result.anchorInOtherSymbol, 'StormEffect.Apply');
  });

  it('an anchor in the named class: no warning', () => {
    assert.equal(located('SafetyEffect.Apply', 'state.AddSafety();').anchorInOtherSymbol, undefined);
  });
});
