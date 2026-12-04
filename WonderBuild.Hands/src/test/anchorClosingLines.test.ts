import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { findNormalizedAnchorRange } from '../core/locator/normalizedTextScanner';
import { createMockSnapshot } from './mockDocument';

// The e2e case: one anchor line no longer matches exactly, so the token fallback matches the anchor; the anchor's
// closing '}' must still be part of the range, or replacing the range leaves an extra '}' behind.
const lines = [
  'public object Convert(object? value)',
  '{',
  '    if (value is bool boolValue)',
  '    {',
  '        return boolValue ? Visibility.Collapsed : Visibility.Visible; // edited',
  '    }',
  '',
  '    return Visibility.Visible;',
  '}'
];
const anchor = ['if (value is bool boolValue)', '{', '    return boolValue ? Visibility.Collapsed : Visibility.Visible;', '}'].join('\n');

describe('findNormalizedAnchorRange (closing lines of a fuzzy match)', () => {
  for (const strict of [true, false]) {
    it(`takes the anchor's closing brace after the last matched line (strict: ${strict})`, () => {
      const doc = createMockSnapshot(lines.join('\n'));
      const span = findNormalizedAnchorRange(doc, anchor, 0, lines.length - 1, { strict });
      assert.deepEqual([span?.startPos.line, span?.endPos.line], [2, 5]);
    });
  }

  it('does not take a closing line the anchor does not have', () => {
    const doc = createMockSnapshot(lines.join('\n'));
    const withoutBrace = anchor.split('\n').slice(0, 3).join('\n');
    const span = findNormalizedAnchorRange(doc, withoutBrace, 0, lines.length - 1, { strict: true });
    assert.equal(span?.endPos.line, 4);
  });

  it('takes several closing lines in order, across blank lines, and stops at the first that differs', () => {
    const doc = createMockSnapshot(['call(a, () => {', '  run(x); // edited', '', '});', '}', 'next();'].join('\n'));
    const span = findNormalizedAnchorRange(doc, 'call(a, () => {\n  run(x);\n});\n}', 0, 5, { strict: true });
    assert.equal(span?.endPos.line, 4);
    const partial = findNormalizedAnchorRange(doc, 'call(a, () => {\n  run(x);\n});\n)', 0, 5, { strict: true });
    assert.equal(partial?.endPos.line, 3);
  });
});
