import { defineConfig, devices } from '@playwright/test';

// Runs against the real server, which the CI job "browser" starts.
export default defineConfig({
  testDir: 'e2e',
  forbidOnly: true,
  workers: 1,
  timeout: 60_000,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: {
    ...devices['Desktop Chrome'],
    baseURL: 'https://localhost:8443',
    // The certificate is made for the run.
    ignoreHTTPSErrors: true,
    trace: 'retain-on-failure',
  },
});
