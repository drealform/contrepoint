import './setup';
import { mockVscode } from './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { buildOutline, buildTestOutline, containsPrivateField, isRecordDeclaration, isTestSource, toGeneratedPropertyName } from '../commands/symbolOutline';

const kinds = mockVscode.SymbolKind as Record<string | number, string | number>;
for (const [name, value] of Object.entries({ ...kinds })) {
  kinds[value as number] = name;
}

function sym(name: string, kind: string, line: number, children: any[] = [], endLine: number = line, selectionLine: number = line): any {
  return {
    name,
    kind: (mockVscode.SymbolKind as any)[kind],
    range: new mockVscode.Range(line, 0, endLine, 0),
    selectionRange: new mockVscode.Range(selectionLine, 0, selectionLine, 0),
    children
  };
}

describe('symbolOutline.buildOutline', () => {
  it('drops local variables inside functions but keeps top-level variables and hoists namespaces', () => {
    const symbols = [
      sym('logger', 'Variable', 1),
      sym('run', 'Function', 3, [sym('tmp', 'Variable', 4), sym('LIMIT', 'Constant', 5)], 9),
      sym('My.Ns', 'Namespace', 10, [sym('Foo', 'Class', 11)], 20)
    ];

    const outline = buildOutline(symbols, null);

    assert.deepEqual(outline.map(o => `${o.kind}:${o.name}`), ['variable:logger', 'function:run', 'class:Foo']);
    assert.equal(outline[1].children, undefined);
  });

  it('drops plain private fields but maps attributed fields to generated properties', () => {
    const lines = [
      'class A {',
      '  private int _plain;',
      '  [ObservableProperty]',
      '  private int _count;',
      '  [ObservableProperty] private string _title;',
      '  private int _unattributed;',
      '}'
    ];
    const outline = buildOutline([sym('A', 'Class', 0, [
      sym('_plain : int', 'Field', 1),
      sym('_count : int', 'Field', 3),
      sym('_title : string', 'Field', 4),
      sym('_unattributed : int', 'Field', 5)
    ], 6)], lines);

    assert.deepEqual(outline[0].children?.map(c => `${c.kind}:${c.name}`), [
      'property:Count : int',
      'property:Title : string'
    ]);
  });

  it('merges getter/setter pairs into one property', () => {
    const outline = buildOutline(
      [sym('C', 'Class', 0, [sym('(get) value', 'Property', 1, [], 2), sym('(set) value', 'Property', 3, [], 4)], 5)],
      null
    );

    assert.equal(outline[0].children?.length, 1);
    assert.equal(outline[0].children?.[0].name, 'value');
    assert.equal(outline[0].children?.[0].endLine, 5);
  });

  it('extracts base class and implemented interfaces from single and multi-line declarations', () => {
    const singleLine = ['public sealed class TaskTabViewModel : ViewModelBase, IDisposable', '{', '}'];
    const outlineSingle = buildOutline([sym('TaskTabViewModel', 'Class', 0, [], 2)], singleLine);
    assert.equal(outlineSingle[0].name, 'TaskTabViewModel : ViewModelBase, IDisposable');

    const multiLine = ['public class WpfAudioPlayer :', '    IAudioPlayer,', '    INarratorProvider', '{', '}'];
    const outlineMulti = buildOutline([sym('WpfAudioPlayer', 'Class', 0, [], 4)], multiLine);
    assert.equal(outlineMulti[0].name, 'WpfAudioPlayer : IAudioPlayer, INarratorProvider');
  });

  it('treats only a record keyword right before the type name as a record declaration', () => {
    assert.equal(isRecordDeclaration('public sealed record RunSegment(', 'RunSegment'), true);
    assert.equal(isRecordDeclaration('public record struct Point(int X, int Y);', 'Point'), true);
    assert.equal(isRecordDeclaration('internal record class Box<T>(T Value)', 'Box<T>'), true);
    assert.equal(isRecordDeclaration('public class Ledger // keeps a record of entries', 'Ledger'), false);
    assert.equal(isRecordDeclaration('public class Archive(Record record) /* record */', 'Archive'), false);
    assert.equal(isRecordDeclaration('public class RecordStore', 'RecordStore'), false);
  });

  it('extracts positional C# record parameters as properties', () => {
    const recordLines = [
      'public sealed record RunSegment(',
      '    string R0_BaseContext,',
      '    string? R1_ReboundContext = null,',
      '    IReadOnlyList<string>? HydratedFiles = null',
      ');'
    ];
    const outline = buildOutline([sym('RunSegment', 'Class', 0, [], 4)], recordLines);
    assert.equal(outline[0].kind, 'record');
    assert.deepEqual(outline[0].children?.map(c => `${c.kind}:${c.name}`), [
      'property:R0_BaseContext : string',
      'property:R1_ReboundContext : string?',
      'property:HydratedFiles : IReadOnlyList<string>?'
    ]);
  });

  it('captures optional signature from detail or callable header without changing prompt-facing name', () => {
    const tsLines = [
      'export async function validateToken(token: string, offline: boolean): Promise<boolean> {',
      '  return true;',
      '}'
    ];
    const bareFn = sym('validateToken', 'Function', 0, [], 2);
    const withDetail = { ...sym('otherFn', 'Function', 0, [], 2), detail: '(x: number) => void' };

    const out = buildOutline([bareFn, withDetail], tsLines);
    assert.equal(out[0].name, 'validateToken');
    assert.equal(out[0].signature, 'export async function validateToken(token: string, offline: boolean): Promise<boolean>');
    assert.equal(out[1].name, 'otherFn');
    assert.equal(out[1].signature, '(x: number) => void');
  });
});

describe('symbolOutline helpers', () => {
  it('derives generated property names and detects underscore fields recursively', () => {
    assert.equal(toGeneratedPropertyName('_count : int'), 'Count : int');
    assert.equal(toGeneratedPropertyName('__x'), 'X');

    assert.equal(containsPrivateField([sym('A', 'Class', 0, [sym('_x', 'Field', 1)])]), true);
    assert.equal(containsPrivateField([sym('A', 'Class', 0, [sym('X', 'Field', 1)])]), false);
  });
});

describe('symbolOutline.buildTestOutline', () => {
  const lines = [
    'class FooTests {',
    '  private readonly Fake _fake = new();',
    '  [Fact]',
    '  public void Works() {}',
    '  private static Helper Make() => null;',
    '  [Theory]',
    '  [InlineData(1)]',
    '  public void Theorem(int a) {}',
    '  class Stub {}',
    '}'
  ];

  const tree = () => [sym('FooTests', 'Class', 0, [
    sym('_fake : Fake', 'Field', 1),
    sym('Works()', 'Method', 3, [], 3, 3),
    sym('Make()', 'Method', 4, [], 4, 4),
    sym('Theorem(int a)', 'Method', 7, [], 7, 7),
    sym('Stub', 'Class', 8)
  ], 9)];

  it('detects test sources and filters outline to top-level attributed test methods', () => {
    assert.equal(isTestSource(lines), true);
    assert.equal(isTestSource(['class A {}']), false);

    const [cls] = buildTestOutline(tree(), lines);
    assert.equal(cls.name, 'FooTests');
    assert.deepEqual(cls.children?.map(c => c.name), ['Works()', 'Theorem(int a)']);

    // Classes without test methods are omitted
    assert.deepEqual(buildTestOutline([sym('Helper', 'Class', 0, [sym('Make()', 'Method', 1)])], lines), []);
  });
});
