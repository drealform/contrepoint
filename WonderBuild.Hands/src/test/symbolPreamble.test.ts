import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { findOmittedPreamble, omittedPreambleReason, startIncludingDocComment } from '../core/symbolPreamble';

const declaration = 'public sealed partial class DiagnosticConsoleViewModel : ViewModelBase';
const original = [
  '/// <summary>Diagnostics console.</summary>',
  '[GenViewModel]',
  declaration,
  '{',
  '    private int _a;',
  '}'
].join('\n');

describe('findOmittedPreamble (whole-symbol replace)', () => {
  it('refuses a replacement that starts at the declaration and drops the attributes and doc comment', () => {
    const replacement = `${declaration}\n{\n    private int _a;\n    private int _b;\n}`;

    assert.deepEqual(findOmittedPreamble(original, declaration, replacement), [
      '/// <summary>Diagnostics console.</summary>',
      '[GenViewModel]'
    ]);
  });

  it('accepts a replacement that repeats the preamble', () => {
    const replacement = `[GenViewModel]\n${declaration}\n{\n}`;

    assert.equal(findOmittedPreamble(original, declaration, replacement), undefined);
  });

  it('accepts a replacement that rewrites the preamble before the declaration', () => {
    const replacement = `/// <summary>New text.</summary>\n[GenViewModel(Strict = true)]\n${declaration}\n{\n}`;

    assert.equal(findOmittedPreamble(original, declaration, replacement), undefined);
  });

  it('ignores indentation and spacing differences', () => {
    const indented = original.split('\n').map((line) => `    ${line}`).join('\r\n');
    const replacement = `  [GenViewModel]\n    ${declaration}\n{\n}`;

    assert.equal(findOmittedPreamble(indented, declaration, replacement), undefined);
  });

  it('has nothing to refuse when the symbol has no preamble', () => {
    const plain = `${declaration}\n{\n}`;

    assert.equal(findOmittedPreamble(plain, declaration, `${declaration}\n{\n    int x;\n}`), undefined);
  });

  it('does not judge when the declaration line cannot be found in the span', () => {
    assert.equal(findOmittedPreamble(original, 'class Elsewhere', `${declaration}\n{\n}`), undefined);
    assert.equal(findOmittedPreamble(original, undefined, `${declaration}\n{\n}`), undefined);
  });

  it('works for decorators in other languages', () => {
    const python = '@dataclass\nclass Point:\n    x: int';

    assert.deepEqual(findOmittedPreamble(python, 'class Point:', 'class Point:\n    x: int\n    y: int'), ['@dataclass']);
    assert.equal(findOmittedPreamble(python, 'class Point:', '@dataclass(frozen=True)\nclass Point:\n    x: int'), undefined);
  });

});

describe('startIncludingDocComment (whole-symbol span)', () => {
  const file = [
    'public static class SourceCodeFormatter',   // 0
    '{',                                          // 1
    '    // ordinary comment, not documentation', // 2
    '',                                           // 3
    '    /// <summary>',                          // 4
    '    /// Corrects method headers.',           // 5
    '    /// </summary>',                         // 6
    '    [Pure]',                                 // 7  <- Roslyn's range starts here (attributes, not the doc comment)
    '    public static string Normalize(string? code)', // 8
    '    {',                                      // 9
    '    }'                                       // 10
  ];
  const lineAt = (line: number) => file[line];

  it('extends the span up over the doc comment directly above it', () => {
    assert.equal(startIncludingDocComment(lineAt, 7), 4);
  });

  it('stops at a blank line, so detached comments are not taken', () => {
    assert.equal(startIncludingDocComment(lineAt, 4), 4);
  });

  it('leaves a span without a doc comment above unchanged', () => {
    assert.equal(startIncludingDocComment(lineAt, 1), 1);
    assert.equal(startIncludingDocComment(lineAt, 0), 0);
  });

  it('covers /** */ block doc comments', () => {
    const ts = ['/**', ' * Adds.', ' */', '@Injectable()', 'export class Adder {}'];
    assert.equal(startIncludingDocComment((l) => ts[l], 3), 0);
  });

  it('never takes an ordinary /* */ block, in whole or in part', () => {
    const plain = ['/*', ' * Helper.', ' */', 'void Run() {}'];
    assert.equal(startIncludingDocComment((l) => plain[l], 3), 3);
  });

  it('stops at an expression continued on a line that starts with *', () => {
    const code = ['int x = a', '    * b;', 'void Run() {}'];
    assert.equal(startIncludingDocComment((l) => code[l], 2), 2);
  });

  it('with the doc comment in the span, a replacement that drops it is refused and one that repeats it is not', () => {
    const span = file.slice(startIncludingDocComment(lineAt, 7), 11).join('\n');
    const declaration = 'public static string Normalize(string? code)';

    assert.ok(findOmittedPreamble(span, declaration, `${declaration}\n{\n}`));
    const repeated = `/// <summary>\n/// Corrects method headers.\n/// </summary>\n[Pure]\npublic static string AlignHeader(string? code)\n{\n}`;
    assert.equal(findOmittedPreamble(span, declaration, repeated), undefined);
  });
});

describe('omittedPreambleReason', () => {
  it('builds a short reason naming what was dropped', () => {
    const reason = omittedPreambleReason('DiagnosticConsoleViewModel', ['[GenViewModel]']);

    assert.match(reason, /DiagnosticConsoleViewModel/);
    assert.match(reason, /\[GenViewModel\]/);
  });
});
