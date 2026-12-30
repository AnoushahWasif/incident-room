import { writeFileSync } from 'node:fs';
import { expect, test, type Page } from '@playwright/test';
import { badConnection, signIn, timeline } from './people';

const size = { width: 560, height: 700 };
const pause = (page: Page, ms: number) => page.waitForTimeout(ms);

async function note(page: Page, text: string) {
  const box = page.getByLabel('Add a note');
  await box.click();
  await box.pressSequentially(text, { delay: 28 });
  await page.getByRole('button', { name: 'Add note' }).click();
  await expect(box).toHaveValue('');
}

// Not a test of anything: it plays a short scene at a speed people can follow.
test('two people, side by side', async ({ browser }) => {
  const connection = badConnection();
  const options = { viewport: size, recordVideo: { dir: 'screenshots/raw', size } };
  const adaStart = Date.now();
  const ada = await signIn(browser, 'ada', options);
  const benStart = Date.now();
  const ben = await signIn(browser, 'ben', options, connection.prepare);

  await ada.getByLabel('What happened?').fill('AWS key pushed to a public repo');
  await ada.getByLabel('Severity').selectOption('Critical');
  await ada.getByRole('button', { name: 'Open incident' }).click();
  await ada.getByLabel('Their email').fill('ben@example.test');
  await ada.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(ada.getByText('Made Ben responder.')).toBeVisible();
  await ben.reload();
  await ben.getByRole('link', { name: 'AWS key pushed to a public repo' }).click();
  await expect(ben.getByText('Live: changes show up by themselves.')).toBeVisible();
  await ada.evaluate(() => window.scrollTo(0, 0));

  const scene = Date.now();
  await pause(ada, 1200);
  await note(ada, 'Key disabled. Checking what it was used for.');
  await expect(timeline(ben).first()).toContainText('Key disabled');
  await pause(ada, 1000);
  await note(ben, 'Nobody else used it in the last 90 days.');
  await pause(ben, 1200);
  await connection.cut();
  await expect(ben.getByText('Connection lost.')).toBeVisible();
  await pause(ben, 800);
  await note(ada, 'New key in place.');
  await note(ada, 'Repo history cleaned.');
  await pause(ada, 1500);
  connection.restore();
  await expect(timeline(ben).first()).toContainText('Repo history cleaned.', { timeout: 20_000 });
  await pause(ben, 2500);
  const end = Date.now();

  await ada.context().close();
  await ben.context().close();
  await ada.video()?.saveAs('screenshots/ada.webm');
  await ben.video()?.saveAs('screenshots/ben.webm');
  writeFileSync('screenshots/cut.txt', [scene - adaStart, scene - benStart, end - scene].map((ms) => (ms / 1000).toFixed(2)).join(' ') + '\n');
});
