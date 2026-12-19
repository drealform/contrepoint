/** How often at most an unwatched file's change, or a problems change, is reported (the protocol's 300 ms). */
export const QUIET_INTERVAL_MS = 300;

/**
 * Changes of files the app does not watch (docs/editor-protocol.md, `editor/documentChanged`): at most one notice per
 * file every quiet interval, carrying the version at the time it goes out and no edits or text, only so the app re-reads
 * the unsaved files. A file watched meanwhile drops its pending notice: its changes go out in full, and the app must
 * never read a notice without text as one of them.
 */
export class QuietChanges {
  private readonly pending = new Map<string, ReturnType<typeof setTimeout>>();

  constructor(
    private readonly send: (filePath: string) => void,
    private readonly isWatched: (filePath: string) => boolean,
    private readonly keyOf: (filePath: string) => string = (p) => p,
    private readonly quietMs: number = QUIET_INTERVAL_MS
  ) {}

  public changed(filePath: string): void {
    const key = this.keyOf(filePath);
    if (this.pending.has(key)) return;
    this.pending.set(key, setTimeout(() => {
      this.pending.delete(key);
      if (!this.isWatched(filePath)) this.send(filePath);
    }, this.quietMs));
  }

  /** The file is watched now: a pending notice would follow its full changes with an older version and no text. */
  public drop(filePath: string): void {
    const key = this.keyOf(filePath);
    const timer = this.pending.get(key);
    if (timer === undefined) return;
    clearTimeout(timer);
    this.pending.delete(key);
  }

  public dispose(): void {
    for (const timer of this.pending.values()) clearTimeout(timer);
    this.pending.clear();
  }
}

/** Runs `fire` at most once per interval, at its end, however often `trigger` is called meanwhile. */
export class Throttle {
  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor(private readonly fire: () => void, private readonly ms: number = QUIET_INTERVAL_MS) {}

  public trigger(): void {
    if (this.timer !== undefined) return;
    this.timer = setTimeout(() => {
      this.timer = undefined;
      this.fire();
    }, this.ms);
  }

  public dispose(): void {
    if (this.timer !== undefined) clearTimeout(this.timer);
    this.timer = undefined;
  }
}
