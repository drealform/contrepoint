import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import { armedPasteText, comparedLineCount, findIndentMismatch, indentRepairs, leadingBlankLines } from '../core/indentationCheck';

const expected = ['    /// <summary>', '    /// Gets the name.', '    /// </summary>'].join('\n');

test('a paste with the change\'s indentation has no mismatch, whatever its line endings and trailing spaces', () => {
  assert.equal(findIndentMismatch(expected.replace(/\n/g, '\r\n') + '  \r\n', expected), null);
});

test('a first line that lost its indent is named, with both widths', () => {
  const pasted = ['/// <summary>', '    /// Gets the name.', '    /// </summary>'].join('\n');
  const m = findIndentMismatch(pasted, expected);
  assert.ok(m);
  assert.equal(m.line, 0);
  assert.equal(m.expectedWidth, 4);
  assert.equal(m.actualWidth, 0);
  assert.equal(m.actualLine, '/// <summary>');
});

test('a tab counts as four columns, as the aligner counts it', () => {
  assert.equal(findIndentMismatch(expected.replace(/^ {4}/gm, '\t'), expected), null);
});

test('changed code is the user\'s edit, not a lost indent: no mismatch', () => {
  const edited = ['/// <summary>', '    /// Gets the other name.', '    /// </summary>'].join('\n');
  assert.equal(findIndentMismatch(edited, expected), null);
});

test('a different number of lines is not compared', () => {
  assert.equal(findIndentMismatch(['    /// <summary>', '    /// </summary>'].join('\n'), expected), null);
});

test('the saved document is read from the first non-blank line, over the compared lines', () => {
  const payload = '\n\n' + expected + '\n\n';
  assert.equal(leadingBlankLines(payload), 2);
  assert.equal(comparedLineCount(payload), 3);
});

test('indentRepairs lists only the lines whose indentation differs, by their line in the paste', () => {
  const pasted = ['', '/// <summary>', '    /// Gets the name.', '  /// </summary>'].join('\n');
  assert.deepEqual(indentRepairs(pasted, expected), [
    { pastedLine: 1, expectedIndent: '    ', actualIndentLength: 0 },
    { pastedLine: 3, expectedIndent: '    ', actualIndentLength: 2 }
  ]);
});

test('indentRepairs is empty for a correct paste and null when the code differs', () => {
  assert.deepEqual(indentRepairs(expected, expected), []);
  assert.equal(indentRepairs(['/// <summary>', '    /// Other.', '    /// </summary>'].join('\n'), expected), null);
});

test('armedPasteText: the same code with other whitespace pastes as the armed text', () => {
  const raw = ['/// <summary>', '    /// Gets the name.', '    /// </summary>'].join('\n');
  assert.equal(armedPasteText(raw, expected), expected);
});

test('armedPasteText: the armed text itself, in any line endings, or other text pastes as it is', () => {
  assert.equal(armedPasteText(expected.replace(/\n/g, '\r\n'), expected), undefined);
  assert.equal(armedPasteText('something the user copied', expected), undefined);
  assert.equal(armedPasteText(undefined, expected), undefined);
  assert.equal(armedPasteText('x', '   '), undefined);
});
