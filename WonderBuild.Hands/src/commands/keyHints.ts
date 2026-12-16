/**
 * The keys the extension's own hints name, worded as the app's hints are: the action, then the keys in brackets.
 * The platform is the extension host's, which is the user's own except in a remote window (SSH, WSL, containers),
 * where it is the remote machine's.
 */
export function saveKey(platform: NodeJS.Platform = process.platform): string {
  return platform === 'darwin' ? 'Cmd+S' : 'Ctrl+S';
}

/** The warning shown when Arm & Locate selects code to delete: nothing is on the clipboard, so pasting would be wrong. */
export function deleteHint(targetSymbol: string | null | undefined, platform: NodeJS.Platform = process.platform): string {
  return `Contrepoint: DELETE '${targetSymbol ?? 'selection'}'. Delete the highlighted code, then save (Delete, then ${saveKey(platform)}). Do not paste.`;
}
