export function loadedAt() {
  return performance.getEntriesByType('navigation')[0]?.name ?? location.href;
}
