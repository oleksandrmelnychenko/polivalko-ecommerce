/**
 * Creates an AbortController that aborts automatically after `ms` milliseconds.
 * Safe across all browsers without relying on `AbortSignal.any` / `AbortSignal.timeout`.
 */
export function createTimedAbort(ms: number) {
  const controller = new AbortController();
  let timedOut = false;
  const timer = setTimeout(() => {
    timedOut = true;
    controller.abort();
  }, ms);

  return {
    signal: controller.signal,
    isTimedOut: () => timedOut,
    isAbortedByCaller: () => controller.signal.aborted && !timedOut,
    abort: () => {
      clearTimeout(timer);
      controller.abort();
    },
    cleanup: () => {
      clearTimeout(timer);
    },
  };
}
