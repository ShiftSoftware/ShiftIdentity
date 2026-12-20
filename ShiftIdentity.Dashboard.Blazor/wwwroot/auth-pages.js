let mounted = null;

export function loadedAt() {
  return performance.getEntriesByType('navigation')[0]?.name ?? location.href;
}

export function mount() {
  mounted ??= import('../ShiftSoftware.ShiftIdentity.Blazor/login-js/dist/auth-pages/index.js')
    .then(({ mountAuthPages }) => mountAuthPages());
}

export async function unmount() {
  const pending = mounted;
  mounted = null;
  (await pending)?.();
}
