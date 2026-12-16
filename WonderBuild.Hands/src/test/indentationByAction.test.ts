import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { LocateMutationPayload } from '../ipc/types';
import { locateAndPlan } from '../core/locateAndPlan';
import { PlanMode } from '../core/editPlan';
import { Range, TextSnapshot } from '../core/text';
import { SymbolKind, SymbolNode } from '../core/symbols';

/**
 * Every action that places code keeps the code's own relative indentation, whatever base indent the model wrote it
 * at: the lines after the first stay where they were relative to it (seen 2026-12-15: an expression-bodied member's
 * body flattened to its header's column). Each case is checked in the edited document, in both modes.
 */

const MODES: PlanMode[] = ['arm', 'direct'];
/** The base indents a model writes a snippet at: none, the file's member or statement indent, or deeper. */
const MODEL_BASES = [0, 4, 8, 12];

const indent = (lines: string[], width: number): string[] =>
  lines.map((l) => (l.length === 0 ? '' : ' '.repeat(width) + l));

function edited(document: TextSnapshot, payload: LocateMutationPayload, symbols: SymbolNode[] | undefined, mode: PlanMode): string[] {
  const { plan } = locateAndPlan({ document, symbols, payload, mode, symbolProviderKnown: symbols !== undefined });
  assert.ok(plan.ok, plan.ok ? '' : `${plan.stage}: ${plan.reason}`);
  const text = document.getText();
  const after = text.slice(0, document.offsetAt(plan.editRange.start)) + plan.text + text.slice(document.offsetAt(plan.editRange.end));
  return after.split(/\r\n|\r|\n/);
}

/** The expected lines appear in the document as one run; on a mismatch the assertion shows the run as it came out. */
function assertContainsBlock(lines: string[], expected: string[]): void {
  const start = lines.indexOf(expected[0]);
  assert.deepEqual(start < 0 ? lines : lines.slice(start, start + expected.length), expected);
}

const sym = (name: string, kind: keyof typeof SymbolKind, range: Range, selection: Range, children: SymbolNode[] = []): SymbolNode =>
  ({ name, detail: '', kind: SymbolKind[kind], range, selectionRange: selection, children });

const csLines = [
  'namespace N;',
  '',
  'public sealed class Outer',
  '{',
  '    private int _count;',
  '',
  '    public void Run()',
  '    {',
  '        if (_count > 0)',
  '        {',
  '            Stop();',
  '        }',
  '    }',
  '',
  '    public sealed class Inner',
  '    {',
  '        public int Size() => 1;',
  '    }',
  '}'
];
const csDocument = () => new TextSnapshot({ text: csLines.join('\n'), fileName: '/Outer.cs', languageId: 'csharp' });
const csSymbols = (): SymbolNode[] => [
  sym('Outer', 'Class', new Range(2, 0, 18, 1), new Range(2, 20, 2, 25), [
    sym('_count', 'Field', new Range(4, 4, 4, 23), new Range(4, 16, 4, 22)),
    sym('Run() : void', 'Method', new Range(6, 4, 12, 5), new Range(6, 16, 6, 19)),
    sym('Inner', 'Class', new Range(14, 4, 17, 5), new Range(14, 24, 14, 29), [
      sym('Size() : int', 'Method', new Range(16, 8, 16, 31), new Range(16, 19, 16, 23))
    ])
  ])
];

/** Members at base indent 0; NAME is the member's name. */
const memberShapes: Record<string, string[]> = {
  'expression body with continuation lines': ['public bool NAME(int d) =>', '    !Contains(d) &&', '    ((d > 1 && d < 5) ||', '     (d > 9));'],
  'expression body two levels deep': ['public int NAME(int a, int b) =>', '        a + b;'],
  'fluent chain': ['public int[] NAME() =>', '    _items', '        .Where(x => x % 2 == 0)', '        .ToArray();'],
  'block body with a nested block': ['public void NAME()', '{', '    if (_count > 0)', '    {', '        Stop();', '    }', '}'],
  'wrapped parameters': ['public void NAME(', '    int first,', '    int second)', '{', '    Use(first, second);', '}'],
  'doc comment and attribute': ['/// <summary>Counts.</summary>', '[Obsolete]', 'public int NAME() => _count;'],
  'blank line in the body': ['public void NAME()', '{', '    First();', '', '    Second();', '}']
};

/** Where members go: [label, action, symbol the change names, anchor, the target's indent]. */
const memberTargets: [string, LocateMutationPayload['action'], string, string, number][] = [
  ['InsertBefore a member', 'InsertBefore', 'Added', 'public void Run()', 4],
  ['InsertBefore a nested class member', 'InsertBefore', 'Added', 'public int Size() => 1;', 8],
  ['ReplaceSymbol a member', 'ReplaceSymbol', 'Run', 'public void Run()', 4],
  ['ReplaceSymbol a nested class member', 'ReplaceSymbol', 'Size', 'public int Size() => 1;', 8]
];

describe('indentation by action: C# members', () => {
  for (const [target, action, name, anchor, targetIndent] of memberTargets) {
    for (const [shapeName, shape] of Object.entries(memberShapes)) {
      const code = shape.map((l) => l.replace('NAME', name));
      for (const base of MODEL_BASES) {
        for (const mode of MODES) {
          it(`${target}: ${shapeName}, model at ${base}, ${mode}`, () => {
            const payload: LocateMutationPayload = {
              mutationId: 'm', filePath: '/Outer.cs', action, targetSymbol: name, anchor,
              expectedReplacement: indent(code, base).join('\n')
            };
            assertContainsBlock(edited(csDocument(), payload, csSymbols(), mode), indent(code, targetIndent));
          });
        }
      }
    }
  }
});

/** Statements at base indent 0, replacing the `if` block inside Run (statement indent 8). */
const statementShapes: Record<string, string[]> = {
  'multi-line condition': ['if (_count > 0 &&', '    _count < 10)', '{', '    Stop();', '}'],
  'fluent statement': ['var evens = _items', '    .Where(x => x > 0)', '    .ToArray();'],
  'wrapped call then a statement': ['Log(', '    "stopping",', '    _count);', 'Stop();'],
  'continued assignment': ['_count =', '    _count + 1;']
};

describe('indentation by action: C# ReplaceBlock', () => {
  for (const [shapeName, shape] of Object.entries(statementShapes)) {
    for (const base of MODEL_BASES) {
      for (const mode of MODES) {
        it(`${shapeName}, model at ${base}, ${mode}`, () => {
          const payload: LocateMutationPayload = {
            mutationId: 'm', filePath: '/Outer.cs', action: 'ReplaceBlock',
            anchor: 'if (_count > 0)\n        {\n            Stop();\n        }',
            expectedReplacement: indent(shape, base).join('\n')
          };
          assertContainsBlock(edited(csDocument(), payload, csSymbols(), mode), indent(shape, 8));
        });
      }
    }
  }
});

describe('indentation by action: other languages (anchors only)', () => {
  const cases: [label: string, path: string, language: string, lines: string[], action: LocateMutationPayload['action'], anchor: string, shape: string[], targetIndent: number][] = [
    [
      'XAML InsertBefore a closing tag: element with aligned attributes', '/Panel.xaml', 'xml',
      ['<UserControl>', '    <StackPanel>', '        <Button Content="Run"/>', '    </StackPanel>', '</UserControl>'],
      'InsertBefore', '</StackPanel>',
      ['<Border Padding="4"', '        Margin="2">', '    <TextBlock Text="Hi" />', '</Border>'], 8
    ],
    [
      'TypeScript ReplaceBlock: promise chain', '/handler.ts', 'typescript',
      ['function handle() {', '    const value = 1;', '    replaceMe();', '    return value;', '}'],
      'ReplaceBlock', 'replaceMe();',
      ['load()', '    .then(r => r.json())', '    .catch(() => null);'], 4
    ],
    [
      'Python ReplaceBlock: if/else', '/handler.py', 'python',
      ['def handle():', '    value = 1', '    replace_me()', '    return value'],
      'ReplaceBlock', 'replace_me()',
      ['if value:', '    print(value)', 'else:', '    print("none")'], 4
    ],
    [
      'Python ReplaceBlock: continued expression', '/handler.py', 'python',
      ['def handle():', '    value = 1', '    replace_me()', '    return value'],
      'ReplaceBlock', 'replace_me()',
      ['total = (value +', '         2)'], 4
    ]
  ];

  for (const [label, path, language, lines, action, anchor, shape, targetIndent] of cases) {
    for (const base of MODEL_BASES) {
      for (const mode of MODES) {
        it(`${label}, model at ${base}, ${mode}`, () => {
          const document = new TextSnapshot({ text: lines.join('\n'), fileName: path, languageId: language });
          const payload: LocateMutationPayload = {
            mutationId: 'm', filePath: path, action, targetSymbol: path.slice(1), anchor,
            expectedReplacement: indent(shape, base).join('\n')
          };
          assertContainsBlock(edited(document, payload, undefined, mode), indent(shape, targetIndent));
        });
      }
    }
  }
});

describe('indentation by action: ReplaceFile writes the code as the model wrote it', () => {
  for (const mode of MODES) {
    it(`whole C# file, ${mode}`, () => {
      const file = ['namespace N;', '', 'public sealed class Outer', '{', '    public bool IsNear(int d) =>', '        !Contains(d) &&', '         d > 1;', '}', ''];
      const payload: LocateMutationPayload = {
        mutationId: 'm', filePath: '/Outer.cs', action: 'ReplaceFile', targetSymbol: 'Outer.cs',
        expectedReplacement: file.join('\n'), baselineText: csLines.join('\n')
      };
      assert.deepEqual(edited(csDocument(), payload, csSymbols(), mode), file);
    });
  }
});
