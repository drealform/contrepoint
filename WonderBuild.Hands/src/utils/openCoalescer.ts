/**
 * Runs `open` once for concurrent calls: a second call while one is in flight shares its promise, so two callers never
 * start two apps. A command call arriving during a startup call still gets its attach: `attach` runs after the
 * in-flight open ends (the user's explicit request brings the app to this window).
 */
export function coalesceOpen<R extends string>(
  command: R,
  open: (reason: R) => Promise<void>,
  attach: (reason: R) => Promise<void>
): (reason: R) => Promise<void> {
  let inFlight: { promise: Promise<void>; reason: R } | undefined;
  return (reason: R) => {
    if (inFlight) {
      const current = inFlight;
      if (reason === command && current.reason !== command) return current.promise.then(() => attach(reason), () => attach(reason));
      return current.promise;
    }
    const promise = open(reason).finally(() => {
      if (inFlight?.promise === promise) inFlight = undefined;
    });
    inFlight = { promise, reason };
    return promise;
  };
}
