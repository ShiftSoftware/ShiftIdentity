let last = Promise.resolve();

// Runs the work while no other tab of this app runs any. Browsers have locks on https and localhost only; elsewhere the
// work waits for this tab's own.
export function locked(work) {
    const run = () => work.invokeMethodAsync("RunAsync");

    if (navigator.locks)
        return navigator.locks.request("auth-sample-session", run);

    const result = last.then(run);

    last = result.catch(() => { });

    return result;
}
