import { expect, type Browser, type BrowserContextOptions, type Page, type WebSocketRoute } from '@playwright/test';

const password = process.env.E2E_PASSWORD ?? '';

/** Signs one of the made-up people in, in a browser of their own. */
export async function signIn(browser: Browser, name: string, options: BrowserContextOptions = {}, prepare: (page: Page) => Promise<void> = () => Promise.resolve()) {
  const context = await browser.newContext(options);
  const page = await context.newPage();
  await prepare(page);
  await page.goto('/');
  await page.getByLabel('Email').fill(`${name}@example.test`);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Your incidents' })).toBeVisible();
  return page;
}

/** Sends a page's live connection through here, so a test can cut it and keep it down. */
export function badConnection() {
  let down = false;
  const open = new Set<WebSocketRoute>();
  return {
    prepare: (page: Page) =>
      page.routeWebSocket(/\/live/, (socket) => {
        if (down) {
          void socket.close();
          return;
        }
        open.add(socket);
        socket.connectToServer();
      }),
    cut: async () => {
      down = true;
      await Promise.all([...open].map((socket) => socket.close()));
      open.clear();
    },
    restore: () => {
      down = false;
    },
  };
}

export const timeline = (page: Page) => page.getByRole('list', { name: 'Timeline, newest first' }).getByRole('listitem');
