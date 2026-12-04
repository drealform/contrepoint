import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { USER_ONLY_SETTING_KEYS } from '../utils/legacySettings';

// out/test → the extension folder.
const manifest = JSON.parse(fs.readFileSync(path.join(__dirname, '..', '..', 'package.json'), 'utf8')) as {
  contributes: { configuration: { properties?: Record<string, { scope?: string }> } | Array<{ properties?: Record<string, { scope?: string }> }> };
};
const properties = Object.assign({}, ...[manifest.contributes.configuration].flat().map((c) => c.properties ?? {})) as Record<string, { scope?: string }>;

describe('package.json setting scopes', () => {
  // A cloned repository's .vscode/settings.json must never choose a program Contrepoint starts or a DLL it loads.
  it('declares every setting that names a program, project or plug-in as user (machine) scope', () => {
    for (const key of USER_ONLY_SETTING_KEYS) {
      assert.equal(properties[`wb.${key}`]?.scope, 'machine', `wb.${key}`);
    }
  });
});
