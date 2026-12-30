import { defineConfig, devices } from '@playwright/test';

// Runs against the Docker Compose stack. RECORDING=1 plays the scene for the README instead of testing.
export default defineConfig({
  testDir: 'e2e',
  testMatch: process.env.RECORDING ? 'recording.spec.ts' : 'two-people.spec.ts',
  forbidOnly: true,
  workers: 1,
  timeout: 120_000,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: {
    ...devices['Desktop Chrome'],
    baseURL: 'https://localhost:8443',
    // The certificate is made for the run.
    ignoreHTTPSErrors: true,
    trace: 'retain-on-failure',
  },
});
