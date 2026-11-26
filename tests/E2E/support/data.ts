/**
 * Resettable data fixture. The database starts empty (E0), so there is nothing to reset yet.
 * Each epic that adds data extends this function (e.g. calls a test-only reset or reseeds through
 * the API) so every test begins from the same state. Browser state is already isolated per test
 * by Playwright (a new context each time).
 */
export async function resetData(): Promise<void> {
  // Intentionally empty until E1 provides something to reset.
}
