import { defineConfig, devices } from '@playwright/test';

// Regenerates the README screenshots in docs/images with `pnpm screenshots`, against the same release build as the
// E2E tests. Not part of the E2E run.
export default defineConfig({
  testDir: 'e2e',
  testMatch: '*.screenshot.ts',
  workers: 1,
  reporter: 'list',
  use: {
    ...devices['Desktop Chrome'],
    viewport: { width: 1440, height: 720 },
    deviceScaleFactor: 2,
    colorScheme: 'light',
    trace: 'off',
  },
});
