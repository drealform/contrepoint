/**
 * The time an edit command may take, from its arrival, to reach its edit. Past it the command ends without editing,
 * and the Brain is told so. The Brain waits longer for an answer (HandsBridgeClient.DefaultEditCommandTimeoutMs), so Hands'
 * own answer arrives first and is true.
 */
export const EDIT_TIME_LIMIT_MS = 30_000;

/**
 * One edit command's permission to change the editor or the file. A command calls tryCommit once, right before its
 * edit; false means the time limit has passed, and the command must end without changing anything.
 * Anything the command changes before it commits (disarming, showing the file, reloading a stale buffer) is checked
 * with isLive right before, and again after every wait: past the limit the next command may be running.
 */
export class EditTicket {
  private committed: boolean;
  private expired = false;

  constructor(private readonly deadline: number, private readonly now: () => number = Date.now, committed = false) {
    this.committed = committed;
  }

  /** A ticket that never expires, for commands run outside the queue (tests, the user's own commands). */
  public static unlimited(): EditTicket {
    return new EditTicket(Number.POSITIVE_INFINITY);
  }

  public get isCommitted(): boolean {
    return this.committed;
  }

  /** True while the command may still change the editor: it has committed, or its time limit has not passed. */
  public get isLive(): boolean {
    return this.committed || (!this.expired && this.now() <= this.deadline);
  }

  public tryCommit(): boolean {
    if (this.committed) return true;
    if (this.expired || this.now() > this.deadline) return false;
    this.committed = true;
    return true;
  }

  /**
   * Ends the ticket's time unless it has committed; true when it did. The queue calls it before it starts the next
   * command, so which came first is decided here and not by the clock: the timer can fire while Date.now() still reads
   * the deadline, and a late tryCommit in that millisecond was let through after the next command had started.
   */
  public expire(): boolean {
    if (this.committed) return false;
    this.expired = true;
    return true;
  }
}

/**
 * Runs the commands that change the editor one at a time, in arrival order. The editor is shared: two of them at once
 * (an apply the Brain gave up on and the next one) would edit and save over each other.
 * INVARIANT: the next command starts when the running one has ended, or when its time limit has passed before it
 * committed; it then can no longer commit, so it cannot change anything while the next one runs.
 */
export class EditQueue {
  private tail: Promise<void> = Promise.resolve();

  constructor(private readonly limitMs: number = EDIT_TIME_LIMIT_MS, private readonly now: () => number = Date.now) {}

  /** abortable: the command calls tryCommit before its first change; otherwise it is committed from the start. */
  public run<T>(command: (ticket: EditTicket) => Promise<T> | T, abortable: boolean): Promise<T> {
    const deadline = this.now() + this.limitMs;
    let release!: () => void;
    const slot = new Promise<void>((resolve) => { release = resolve; });
    const previous = this.tail;
    this.tail = previous.then(() => slot);

    return previous.then(() => {
      const ticket = new EditTicket(deadline, this.now, !abortable);
      let timer: ReturnType<typeof setTimeout> | undefined;
      if (abortable) {
        timer = setTimeout(() => { if (ticket.expire()) release(); }, Math.max(0, deadline - this.now()) + 1);
      }

      const running = Promise.resolve().then(() => command(ticket));
      const done = () => { if (timer !== undefined) clearTimeout(timer); release(); };
      running.then(done, done);
      return running;
    });
  }
}

/** The one queue every edit command of this window goes through. */
export const editQueue = new EditQueue();
