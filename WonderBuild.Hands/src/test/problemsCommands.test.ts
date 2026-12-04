import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { DiagnosticSeverity, Range, Uri } from './setup';
import { collectProblems, DiagnosticEntries, summarizeProblems } from '../commands/problemsCommands';

const diag = (line: number, severity: DiagnosticSeverity, message: string, code?: string | { value: string }) =>
  ({ range: new Range(line, 2, line, 3), severity, message, code }) as any;

const entries: DiagnosticEntries = [
  [Uri.file('/ws/b.ts') as any, [diag(9, DiagnosticSeverity.Warning, 'unused x', 'W1'), diag(4, DiagnosticSeverity.Error, 'bad\n  type')]],
  [Uri.file('/ws/a.cs') as any, [diag(0, DiagnosticSeverity.Information, 'info'), diag(2, DiagnosticSeverity.Error, 'missing', { value: 'CS0103' })]]
];
const relative = (uri: any) => uri.fsPath.replace('/ws/', '');

describe('problems list', () => {
  it('counts errors and warnings only', () => {
    assert.deepEqual(summarizeProblems(entries), { errorCount: 2, warningCount: 1 });
  });

  it('collects errors sorted by file and line, folding messages onto one line', () => {
    assert.deepEqual(collectProblems(entries, false, relative), [
      { filePath: 'a.cs', line: 3, column: 3, isWarning: false, code: 'CS0103', message: 'missing' },
      { filePath: 'b.ts', line: 5, column: 3, isWarning: false, code: null, message: 'bad type' }
    ]);
  });

  it('counts and copies a problem reported by two sources once', () => {
    const twice: DiagnosticEntries = [
      [Uri.file('C:\\ws\\a.cs') as any, [diag(2, DiagnosticSeverity.Error, 'missing', 'CS1061')]],
      [Uri.file('c:/ws/a.cs') as any, [diag(2, DiagnosticSeverity.Error, 'missing', { value: 'CS1061' })]]
    ];
    assert.deepEqual(summarizeProblems(twice), { errorCount: 1, warningCount: 0 });
    assert.equal(collectProblems(twice, false, () => 'a.cs').length, 1);
  });

  it('keeps two errors on one line when their columns differ', () => {
    const sameLine: DiagnosticEntries = [
      [Uri.file('/ws/a.cs') as any, [diag(2, DiagnosticSeverity.Error, 'missing'), { ...diag(2, DiagnosticSeverity.Error, 'missing'), range: new Range(2, 9, 2, 10) }]]
    ];
    assert.deepEqual(collectProblems(sameLine, false, relative).map((p) => p.column), [3, 10]);
  });

  it('puts warnings after all errors when asked for them', () => {
    const problems = collectProblems(entries, true, relative);
    assert.deepEqual(problems.map((p) => `${p.filePath}:${p.line}:${p.isWarning}`), ['a.cs:3:false', 'b.ts:5:false', 'b.ts:10:true']);
  });
});
