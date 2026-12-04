import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'node:fs';
import * as path from 'node:path';

interface Keybinding {
  command: string;
  key?: string;
  win?: string;
  mac?: string;
  linux?: string;
}

// out/test → the extension folder.
const manifest = JSON.parse(fs.readFileSync(path.join(__dirname, '..', '..', 'package.json'), 'utf8')) as {
  contributes: { keybindings: Keybinding[] };
};

describe('package.json keybindings', () => {
  // VS Code on Windows takes a binding's "win" key, else its "linux" key, and only then "key" (its
  // bindToCurrentPlatform); Show or Open App had Ctrl+Shift+Alt+D on Windows that way (0.5.19 to 0.5.21).
  it('a binding with a Linux key names its Windows key too', () => {
    for (const binding of manifest.contributes.keybindings.filter(k => k.linux)) {
      assert.ok(binding.win, `${binding.command} has "linux" but no "win": Windows would get ${binding.linux}`);
    }
  });

  it('Show or Open App is Ctrl+Alt+D on Windows', () => {
    const focus = manifest.contributes.keybindings.find(k => k.command === 'wb.focusBrain');
    assert.equal(focus?.win ?? focus?.key, 'ctrl+alt+d');
  });
});
