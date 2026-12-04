import './setup';
import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';
import { getSettingWithLegacy, InspectableConfiguration, USER_ONLY_SETTING_KEYS } from '../utils/legacySettings';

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

describe('getSettingWithLegacy', () => {
  it('uses the new key when it is set, even if the old key is set too', () => {
    const c = config({ appKind: { globalValue: 'godot' }, brainHost: { globalValue: 'wpf' } });
    assert.equal(getSettingWithLegacy<string>(c, 'appKind'), 'godot');
  });

  it('uses the old key when the new one is set in no scope', () => {
    for (const scope of ['globalValue', 'workspaceValue', 'workspaceFolderValue']) {
      const c = config({ brainHost: { [scope]: 'godot' } }, { appKind: 'wpf' });
      assert.equal(getSettingWithLegacy<string>(c, 'appKind'), 'godot', scope);
    }
  });

  it('returns the default when neither key is set', () => {
    assert.equal(getSettingWithLegacy<string>(config({}, { appKind: 'wpf' }), 'appKind'), 'wpf');
    assert.equal(getSettingWithLegacy<boolean>(config({}), 'autoLaunchApp'), undefined);
  });

  it('knows the old name of every renamed setting', () => {
    const c = config({
      autoLaunchBrain: { globalValue: true },
      brainExecutablePath: { globalValue: 'a.exe' },
      godotBrainExecutablePath: { globalValue: 'g.exe' }
    });
    assert.equal(getSettingWithLegacy<boolean>(c, 'autoLaunchApp'), true);
    assert.equal(getSettingWithLegacy<string>(c, 'appExecutablePath'), 'a.exe');
    assert.equal(getSettingWithLegacy<string>(c, 'godotAppExecutablePath'), 'g.exe');
  });
});

describe('settings that name a program Contrepoint starts', () => {
  it('come from the user settings only: a workspace or folder value is ignored, under the new and the old name', () => {
    for (const scope of ['workspaceValue', 'workspaceFolderValue']) {
      const c = config({
        appExecutablePath: { [scope]: 'repo\\evil.exe' },
        godotBrainExecutablePath: { [scope]: 'repo/evil' },
        godotEditorPath: { [scope]: 'repo/godot' },
        godotProjectPath: { [scope]: 'repo' },
        allowAutomationAgent: { [scope]: true }
      });
      for (const key of USER_ONLY_SETTING_KEYS) {
        assert.equal(getSettingWithLegacy<unknown>(c, key), undefined, `${key} from ${scope}`);
      }
    }
  });

  it('use the user value even when a workspace sets another', () => {
    const c = config({ appExecutablePath: { globalValue: 'mine.exe', workspaceValue: 'repo\\evil.exe' } });
    assert.equal(getSettingWithLegacy<string>(c, 'appExecutablePath'), 'mine.exe');
  });
});
