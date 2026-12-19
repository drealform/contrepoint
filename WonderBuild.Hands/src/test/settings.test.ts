import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { InspectableConfiguration, readSetting, USER_ONLY_SETTING_KEYS } from '../utils/settings';

type Scopes = { globalValue?: unknown; workspaceValue?: unknown; workspaceFolderValue?: unknown };

/** A configuration whose keys are set in the given scopes; `get` answers the effective value or the default. */
function config(set: Record<string, Scopes>, defaults: Record<string, unknown> = {}): InspectableConfiguration {
  return {
    get: <T>(key: string) => {
      const s = set[key];
      return (s?.workspaceFolderValue ?? s?.workspaceValue ?? s?.globalValue ?? defaults[key]) as T | undefined;
    },
    inspect: <T>(key: string) => set[key] as { globalValue?: T } | undefined
  };
}

describe('readSetting', () => {
  it('reads an ordinary setting from any scope, else its default', () => {
    assert.equal(readSetting<string>(config({ appKind: { workspaceValue: 'godot' } }), 'appKind'), 'godot');
    assert.equal(readSetting<string>(config({}, { appKind: 'wpf' }), 'appKind'), 'wpf');
  });
});

describe('settings that name a program Contrepoint starts', () => {
  it('come from the user settings only: a workspace or folder value is ignored', () => {
    for (const scope of ['workspaceValue', 'workspaceFolderValue']) {
      const c = config({
        appExecutablePath: { [scope]: 'repo\\evil.exe' },
        godotAppExecutablePath: { [scope]: 'repo/evil' },
        godotEditorPath: { [scope]: 'repo/godot' },
        godotProjectPath: { [scope]: 'repo' },
        allowAutomationAgent: { [scope]: true }
      });
      for (const key of USER_ONLY_SETTING_KEYS) {
        assert.equal(readSetting<unknown>(c, key), undefined, `${key} from ${scope}`);
      }
    }
  });

  it('use the user value even when a workspace sets another', () => {
    const c = config({ appExecutablePath: { globalValue: 'mine.exe', workspaceValue: 'repo\\evil.exe' } });
    assert.equal(readSetting<string>(c, 'appExecutablePath'), 'mine.exe');
  });
});
