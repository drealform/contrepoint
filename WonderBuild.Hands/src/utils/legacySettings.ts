/** The part of vscode.WorkspaceConfiguration the helper needs (also what tests fake). */
export interface InspectableConfiguration {
  get<T>(section: string): T | undefined;
  inspect<T>(section: string): { globalValue?: T; workspaceValue?: T; workspaceFolderValue?: T } | undefined;
}

/** Settings renamed when Brain/Hands stopped being user-facing names: new key (under `wb.`) -> old key. */
export const LEGACY_SETTING_KEYS: Readonly<Record<string, string>> = {
  autoLaunchApp: 'autoLaunchBrain',
  appExecutablePath: 'brainExecutablePath',
  appKind: 'brainHost',
  godotAppExecutablePath: 'godotBrainExecutablePath'
};

/**
 * Settings that name a program, project or plug-in Contrepoint starts or loads. Only the user's own settings count:
 * a value from a workspace or folder (a cloned repository's .vscode/settings.json) is ignored, so opening a repository
 * can never make Contrepoint run code of the repository's choosing. package.json marks them "machine" scope as well;
 * reading them here keeps the old, undeclared names out of a workspace's reach too.
 */
export const USER_ONLY_SETTING_KEYS: ReadonlySet<string> = new Set([
  'appExecutablePath', 'godotEditorPath', 'godotProjectPath', 'godotAppExecutablePath', 'allowAutomationAgent'
]);

function isSet(config: InspectableConfiguration, key: string): boolean {
  const info = config.inspect<unknown>(key);
  return info !== undefined && (info.globalValue !== undefined || info.workspaceValue !== undefined || info.workspaceFolderValue !== undefined);
}

/**
 * Reads `key`; when it is not set in any scope, the value of its old key (if that one is set) so existing settings keep
 * working; otherwise the new key's default. A key in {@link USER_ONLY_SETTING_KEYS} (and its old key) is read from the
 * user's settings only, and is undefined when the user has not set it.
 */
export function getSettingWithLegacy<T>(config: InspectableConfiguration, key: string, legacyKey: string | undefined = LEGACY_SETTING_KEYS[key]): T | undefined {
  if (USER_ONLY_SETTING_KEYS.has(key)) {
    return config.inspect<T>(key)?.globalValue ?? (legacyKey ? config.inspect<T>(legacyKey)?.globalValue : undefined);
  }
  if (legacyKey && !isSet(config, key) && isSet(config, legacyKey)) return config.get<T>(legacyKey);
  return config.get<T>(key);
}
