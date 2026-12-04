import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { Range } from '../core/text';
import { wholeLineDeleteSpan } from '../core/editPlan';
import { createMockSnapshot } from './mockDocument';

/** Deletes from column 0 of line 'from' to 'endChar' of line 'to' (the end of that line by default); returns the lines left. */
function deleteSpan(lines: string[], from: number, to: number, endChar = lines[to].length): string[] {
  const text = lines.join('\n');
  const doc = createMockSnapshot(text);
  const span = wholeLineDeleteSpan(doc, new Range(from, 0, to, endChar));
  return (text.slice(0, doc.offsetAt(span.start)) + text.slice(doc.offsetAt(span.end))).split('\n');
}

describe('wholeLineDeleteSpan (no empty lines left where deleted code was)', () => {
  const cases: { name: string; lines: string[]; from: number; to: number; endChar?: number; left: string[] }[] = [
    { name: 'keeps one blank line between the neighbours', lines: ['}', '', 'class X', '{', '}', '', 'class Y'], from: 2, to: 4, left: ['}', '', 'class Y'] },
    { name: 'adds no blank line between neighbours that had none', lines: ['a', 'X', 'b'], from: 1, to: 1, left: ['a', 'b'] },
    { name: 'keeps the blank line before when none follows', lines: ['a', '', 'X', 'b'], from: 2, to: 2, left: ['a', '', 'b'] },
    { name: 'leaves no blank first line at the top of the file', lines: ['X', '', 'b'], from: 0, to: 0, left: ['b'] },
    { name: 'keeps the final line break at the end of the file', lines: ['a', '', 'X', ''], from: 2, to: 2, left: ['a', ''] },
    { name: 'takes the line break before it at the end of a file without a final one', lines: ['a', '', 'X'], from: 2, to: 2, left: ['a', ''] },
    { name: 'code following on its last line takes its place and indentation', lines: ['a', '    class X', '    {', '    } class Y { }', 'c'], from: 1, to: 3, endChar: 5, left: ['a', '    class Y { }', 'c'] }
  ];

  for (const tc of cases) {
    it(tc.name, () => assert.deepEqual(deleteSpan(tc.lines, tc.from, tc.to, tc.endChar), tc.left));
  }
});
