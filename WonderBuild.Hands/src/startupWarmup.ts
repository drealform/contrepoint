/**
 * Whether a window warms the symbol outline as soon as VS Code starts. Hands activates in every window, but only
 * workspaces where the Brain has connected before pay for the warm-up ('auto'): unrelated projects never get the
 * language-server load. The setting 'wb.warmupOnStartup' can force it on ('always') or off ('never').
 */

/** workspaceState key set the first time a Brain connects to this workspace's window. */
export const BRAIN_USED_KEY = 'wb.brainUsedInWorkspace';

/** workspaceState key for the scopes of the Brain's last outline request: the warm-up outlines their files first. */
export const LAST_SCOPES_KEY = 'wb.lastScopePatterns';

/** Files outlined at once by the startup warm-up: low, so it does not compete with the user's own editing. */
export const STARTUP_WARMUP_CONCURRENCY = 4;

export type WarmupOnStartupMode = 'auto' | 'always' | 'never';

export function shouldWarmUpOnStartup(mode: string | undefined, brainUsedBefore: boolean, hasWorkspace: boolean): boolean {
  if (!hasWorkspace) {
    return false;
  }

  switch (mode) {
    case 'always':
      return true;
    case 'never':
      return false;
    default:
      return brainUsedBefore;
  }
}
