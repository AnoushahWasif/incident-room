import { execFileSync } from 'node:child_process';
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { badConnection, signIn, timeline } from './people';

async function addNote(page: Page, text: string) {
  await page.getByLabel('Add a note').fill(text);
  await page.getByRole('button', { name: 'Add note' }).click();
  await expect(page.getByLabel('Add a note')).toHaveValue('', { timeout: 20_000 });
}

async function expectAccessible(page: Page) {
  const { violations } = await new AxeBuilder({ page }).analyze();
  expect(violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)).toEqual([]);
}

test('two people handle an incident, one of them on a bad connection', async ({ browser }) => {
  const connection = badConnection();
  const ben = await signIn(browser, 'ben', {}, connection.prepare);
  const ada = await signIn(browser, 'ada');
  await expect(ben.getByRole('link', { name: 'Laptop stolen from a car' })).toBeVisible();
  await expectAccessible(ben);

  await ada.getByLabel('What happened?').fill('AWS key pushed to a public repo');
  await ada.getByLabel('Severity').selectOption('Critical');
  await ada.getByRole('button', { name: 'Open incident' }).click();
  await expect(ada.getByText('Live: changes show up by themselves.')).toBeVisible();
  await ada.getByLabel('Their email').fill('ben@example.test');
  await ada.getByRole('button', { name: 'Save' }).click();
  await expect(ada.getByText('Made Ben responder.')).toBeVisible();

  await ben.reload();
  await ben.getByRole('link', { name: 'AWS key pushed to a public repo' }).click();
  await expect(ben.getByText('Live: changes show up by themselves.')).toBeVisible();
  await addNote(ada, 'Key disabled in the console. Checking what it was used for.');
  await expect(timeline(ben).first()).toContainText('Key disabled in the console.');
  await addNote(ben, 'No use outside our own addresses in the last 90 days.');
  await expect(timeline(ada).first()).toContainText('No use outside our own addresses');

  // Both have the same task open. Ben saves first, and Ada is told and shown what it says now.
  await ada.getByLabel('New task').fill('Tell the customers');
  await ada.getByRole('button', { name: 'Add task' }).click();
  await ada.getByRole('button', { name: 'Edit Tell the customers' }).click();
  await ben.getByRole('button', { name: 'Edit Tell the customers' }).click();
  await ben.getByLabel('Task', { exact: true }).fill('Tell the two affected customers');
  await ben.getByRole('button', { name: 'Save task' }).click();
  await expect(ada.getByText('Ben changed this while you were editing.')).toBeVisible();
  await ada.screenshot({ path: 'screenshots/same-task.png', fullPage: true });
  await ada.getByRole('button', { name: 'Keep theirs' }).click();
  await ada.getByRole('checkbox', { name: /Tell the two affected customers/ }).check();
  await expect(ben.getByRole('checkbox', { name: /Tell the two affected customers/ })).toBeChecked();
  await ada.getByLabel('Severity').selectOption('Medium');
  await expect(ben.getByText('Changed the severity from critical to medium.')).toBeVisible();

  await connection.cut();
  await expect(ben.getByText('Connection lost.')).toBeVisible();
  await addNote(ada, 'New key in place, deploy is green.');
  await addNote(ada, 'Repo history cleaned.');
  await expect(timeline(ben)).toHaveCount(8);
  await ben.screenshot({ path: 'screenshots/reconnecting.png', fullPage: true });
  connection.restore();
  await expect(timeline(ben)).toHaveCount(10, { timeout: 20_000 });
  await expect(ben.getByText('Live: changes show up by themselves.')).toBeVisible();
  await expect(timeline(ben).first()).toContainText('#10');
  await expect(timeline(ben).nth(1)).toContainText('#9');

  await expectAccessible(ada);
  await ada.screenshot({ path: 'screenshots/incident.png', fullPage: true });
  await ada.setViewportSize({ width: 390, height: 844 });
  await ada.screenshot({ path: 'screenshots/incident-phone.png' });
  const tooWide = await ada.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
  expect(tooWide).toBe(false);

  // One of the two copies of the server dies. Whoever was on it moves to the other.
  execFileSync('docker', ['compose', 'kill', 'app1'], { cwd: '..' });
  await addNote(ada, 'Still here after a server died.');
  await expect(timeline(ben).first()).toContainText('Still here after a server died.', { timeout: 30_000 });
  await addNote(ben, 'Me too.');
  await expect(timeline(ada).first()).toContainText('Me too.', { timeout: 30_000 });
  await expect(timeline(ben)).toHaveCount(12);
  execFileSync('docker', ['compose', 'start', 'app1'], { cwd: '..' });

  await ada.getByRole('button', { name: 'Remove Ben' }).click();
  await expect(ben.getByRole('heading', { name: 'You’re no longer on this incident' })).toBeVisible();
  await expect(ben.getByText('Key disabled')).toHaveCount(0);
});
