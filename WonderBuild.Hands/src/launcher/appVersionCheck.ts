import { HostInfoRequest } from '../ipc/types';
import { compareVersions } from './appRelease';

/** The button of the warning: closes the running app the normal way, then opens it as Show or Open App does. */
export const REOPEN_ACTION = 'Close and reopen';

/** A development build's version: none, or a 0.0.0 / dev placeholder. Such versions are never compared. */
export function isDevVersion(version: string | null | undefined): boolean {
  const v = (version ?? '').trim();
  return v.length === 0 || /^0\.0\.0(\.0)?([-+].*)?$/.test(v) || /dev/i.test(v);
}

/** The Show or Open App shortcut as this system binds it (package.json keybindings). */
export function openAppShortcut(platform: NodeJS.Platform = process.platform): string {
  if (platform === 'darwin') return 'Cmd+Alt+D';
  if (platform === 'linux') return 'Ctrl+Shift+Alt+D';
  return 'Ctrl+Alt+D';
}

/**
 * The warning to show when the running app is older than this extension, or null. An app that sent no version (one
 * from before it said so in host/getInfo) is older. A newer app is not warned about: reopening would start this
 * extension's older version. A different protocol always warns, with the stronger wording.
 * Development builds (either version empty or a placeholder) are never warned about.
 */
export function staleAppWarning(
  extensionVersion: string | null | undefined,
  extensionProtocol: number,
  app: HostInfoRequest | null | undefined,
  shortcut: string = openAppShortcut()
): string | null {
  const ext = (extensionVersion ?? '').trim();
  if (isDevVersion(ext)) return null;
  const sent = typeof app?.appVersion === 'string';
  const appVersion = sent ? app!.appVersion!.trim() : null;
  if (sent && isDevVersion(appVersion)) return null;

  const protocolDiffers = typeof app?.protocolVersion === 'number' && app.protocolVersion !== extensionProtocol;
  const older = appVersion === null || compareVersions(appVersion, ext) < 0;
  if (!older && !protocolDiffers) return null;

  const running = appVersion ?? 'an older version';
  const stronger = protocolDiffers ? ', and some features may not work until you reopen it' : '';
  return `Contrepoint ${ext} is installed, but the running app is ${running}${stronger}. ` +
    `Close the app and open it again (${shortcut}) to use ${ext}.`;
}

/**
 * The warning for an app the user set by path, which Hands cannot update: null unless it speaks another protocol than
 * this extension (its version is the user's business; a protocol change means features may fail).
 */
export function userSetAppWarning(extensionProtocol: number, app: HostInfoRequest | null | undefined): string | null {
  const protocol = app?.protocolVersion;
  if (typeof protocol !== 'number' || protocol === extensionProtocol) return null;
  return `The Contrepoint app set by path speaks protocol ${protocol}, this extension ${extensionProtocol}: ` +
    'some features may not work until you update that app.';
}

/**
 * Shows the stale-app warning at most once per connection: `connected()` starts a new connection, `appDescribed()` is
 * the app's host/getInfo (its parameters, or nothing from an older app).
 */
export class StaleAppNotice {
  private warned = false;

  constructor(
    private readonly extensionVersion: () => string | null | undefined,
    private readonly extensionProtocol: number,
    private readonly show: (message: string, app: HostInfoRequest | null) => void
  ) {}

  public connected(): void {
    this.warned = false;
  }

  public appDescribed(app: HostInfoRequest | null | undefined): void {
    if (this.warned) return;
    const message = staleAppWarning(this.extensionVersion(), this.extensionProtocol, app);
    if (!message) return;
    this.warned = true;
    this.show(message, app ?? null);
  }
}
