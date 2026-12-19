/** The part of vscode.WorkspaceConfiguration the helper needs (also what tests fake). */
export interface InspectableConfiguration {
  get<T>(section: string): T | undefined;
  inspect<T>(section: string): { globalValue?: T; workspaceValue?: T; workspaceFolderValue?: T } | undefined;
}

/**
 * Settings that name a program, project or plug-in Contrepoint starts or loads. Only the user's own settings count:
 * a value from a workspace or folder (a cloned repository's .vscode/settings.json) is ignored, so opening a repository
 * can never make Contrepoint run code of the repository's choosing. package.json marks them "machine" scope as well.
 */
export const USER_ONLY_SETTING_KEYS: ReadonlySet<string> = new Set([
  'appExecutablePath', 'godotEditorPath', 'godotProjectPath', 'godotAppExecutablePath', 'allowAutomationAgent'
]);

/** Reads `key` (under `wb.`); a key in {@link USER_ONLY_SETTING_KEYS} from the user's settings only, undefined when unset there. */
export function readSetting<T>(config: InspectableConfiguration, key: string): T | undefined {
  if (USER_ONLY_SETTING_KEYS.has(key)) return config.inspect<T>(key)?.globalValue;
  return config.get<T>(key);
}
