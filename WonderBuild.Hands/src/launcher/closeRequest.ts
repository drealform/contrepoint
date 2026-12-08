/**
 * Close App and Stop Listener asks the Brain to close (`window/closeBrain`). The Brain asks its user first when there
 * is work to lose, as its own window close does, and answers `window/closeAnswer` with `{ closing }` before its
 * connection drops. Hands waits for that answer:
 * - closing: the Brain closes; only the Brain this window started is ended if it then hangs;
 * - cancelled: the user kept it open; Hands keeps listening;
 * - no answer within CLOSE_ANSWER_TIMEOUT_MS: Hands stops listening and leaves the Brain as it is.
 * A Brain from before the answer closes without one: its dropped connection counts as closing.
 */
export const CLOSE_ANSWER_TIMEOUT_MS = 10_000;

export type CloseOutcome = 'closing' | 'cancelled' | 'noAnswer';

let waiter: ((closing: boolean) => void) | null = null;
let inFlight: Promise<CloseOutcome> | null = null;

/** The Brain's `window/closeAnswer`; an answer nobody waits for (Hands gave up) is ignored. */
export function receiveCloseAnswer(params: any): boolean {
    const pending = waiter;
    waiter = null;
    pending?.(params?.closing === true);
    return true;
}

/**
 * Sends the close request and waits for the Brain's answer, its dropped connection, or the timeout. A second request
 * while one waits (Close pressed twice) joins it: the Brain is asked once and both get the same outcome.
 */
export function askBrainToClose(
    send: () => void,
    isConnected: () => boolean,
    timeoutMs: number = CLOSE_ANSWER_TIMEOUT_MS
): Promise<CloseOutcome> {
    inFlight ??= ask(send, isConnected, timeoutMs).finally(() => { inFlight = null; });
    return inFlight;
}

function ask(send: () => void, isConnected: () => boolean, timeoutMs: number): Promise<CloseOutcome> {
    return new Promise<CloseOutcome>((resolve) => {
        let done = false;
        let poll: ReturnType<typeof setInterval> | undefined;
        let timer: ReturnType<typeof setTimeout> | undefined;
        const finish = (outcome: CloseOutcome) => {
            if (done) return;
            done = true;
            waiter = null;
            if (poll) clearInterval(poll);
            if (timer) clearTimeout(timer);
            resolve(outcome);
        };

        waiter = (closing) => finish(closing ? 'closing' : 'cancelled');
        poll = setInterval(() => {
            if (!isConnected()) finish('closing');
        }, 50);
        timer = setTimeout(() => finish('noAnswer'), timeoutMs);
        try {
            send();
        } catch {
            finish(isConnected() ? 'noAnswer' : 'closing');
        }
    });
}
