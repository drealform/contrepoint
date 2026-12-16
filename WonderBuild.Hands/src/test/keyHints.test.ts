import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { deleteHint, saveKey } from '../commands/keyHints';

describe('The keys the extension\'s hints name', () => {
  it('names Cmd+S on macOS and Ctrl+S elsewhere', () => {
    assert.equal(saveKey('darwin'), 'Cmd+S');
    assert.equal(saveKey('win32'), 'Ctrl+S');
    assert.equal(saveKey('linux'), 'Ctrl+S');
  });

  it('words the delete warning as the app does, with the platform\'s save key', () => {
    assert.equal(deleteHint('Total', 'darwin'),
      "Contrepoint: DELETE 'Total'. Delete the highlighted code, then save (Delete, then Cmd+S). Do not paste.");
    assert.equal(deleteHint(undefined, 'win32'),
      "Contrepoint: DELETE 'selection'. Delete the highlighted code, then save (Delete, then Ctrl+S). Do not paste.");
  });
});
