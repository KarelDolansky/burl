import { defineConfig, devices } from '@playwright/test';

// The git commands of the tests must not take index.lock while Burl writes to the same repository.
process.env['GIT_OPTIONAL_LOCKS'] = '0';

const patience = process.env['CI'] !== undefined ? 10_000 : 5_000;

// E2E against the release build in --browser mode (plan section 8); `pnpm build` and
// `dotnet build src/Burl.Host -c Release` must run first. BURL_EXE overrides the executable.
export default defineConfig({
  testDir: 'e2e',
  fullyParallel: true,
  forbidOnly: process.env['CI'] !== undefined,
  reporter: process.env['CI'] !== undefined ? [['github'], ['list']] : 'list',
  timeout: process.env['CI'] !== undefined ? 60_000 : 30_000,
  expect: { timeout: patience, toPass: { timeout: patience } },
  use: {
    ...devices['Desktop Chrome'],
    viewport: { width: 1280, height: 720 },
    trace: 'off',
    screenshot: 'only-on-failure',
  },
});
