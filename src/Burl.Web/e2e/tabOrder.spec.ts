import { execFileSync } from 'node:child_process';
import { basename, join } from 'node:path';
import type { Locator, Page } from '@playwright/test';
import { expect, savedTabs, test } from './burl';

function makeRepositories(workDirectory: string, ...names: string[]): string[] {
  return names.map((name) => {
    const repository = join(workDirectory, name);
    execFileSync('git', ['init', '--quiet', repository]);
    return repository;
  });
}

function tabs(page: Page): Locator {
  return page.getByRole('navigation', { name: 'Repositories' }).getByRole('list');
}

function tab(page: Page, name: string): Locator {
  return tabs(page).getByRole('link', { name, exact: true });
}

/** The whole tab with its close button. */
function whole(page: Page, name: string): Locator {
  return tabs(page)
    .getByRole('listitem')
    .filter({ has: page.getByRole('link', { name, exact: true }) });
}

async function boxOf(part: Locator) {
  const box = await part.boundingBox();
  if (box === null) {
    throw new Error('It is not shown.');
  }
  return { ...box, middle: box.x + box.width / 2 };
}

/** Presses on `part` and moves the pointer until the left edge of the part is at `left`; it stays pressed. */
async function drag(page: Page, part: Locator, left: number): Promise<void> {
  const box = await boxOf(part);
  await page.mouse.move(box.middle, box.y + box.height / 2);
  await page.mouse.down();
  await page.mouse.move(box.middle + left - box.x, box.y + box.height / 2, { steps: 8 });
}

test('a tab is dragged to another place, which a reload and the next start keep', async ({
  openBurl,
  launchBurlAgain,
  restartBurl,
  workDirectory,
}) => {
  const [one = '', two = '', three = ''] = makeRepositories(workDirectory, 'one', 'two', 'three');
  let page = await openBurl([one]);
  for (const repository of [two, three]) {
    expect(await launchBurlAgain([repository])).toEqual({ exitCode: 0, stderr: '' });
  }
  await expect(tab(page, 'three')).toHaveAttribute('aria-current', 'page');

  const second = await boxOf(tab(page, 'two'));
  await drag(page, tab(page, 'one'), second.middle + 5);
  await expect.poll(async () => (await boxOf(tab(page, 'two'))).x).toBeLessThan(second.x - 10);
  await expect(tabs(page).getByRole('link')).toHaveText(['one', 'two', 'three']);
  await page.mouse.up();

  await expect(tabs(page).getByRole('link')).toHaveText(['two', 'one', 'three']);
  await expect(tab(page, 'three')).toHaveAttribute('aria-current', 'page');

  await drag(page, tab(page, 'three'), 0);
  await page.keyboard.press('Escape');
  await page.mouse.up();
  await expect(tabs(page).getByRole('link')).toHaveText(['two', 'one', 'three']);
  await expect(tab(page, 'three')).toHaveCSS('transform', 'none');

  await tab(page, 'one').click();
  await expect(tab(page, 'one')).toHaveAttribute('aria-current', 'page');
  await expect
    .poll(() => savedTabs(workDirectory).map((path) => basename(path)))
    .toEqual(['two', 'one', 'three']);
  await page.reload();
  await expect(tabs(page).getByRole('link')).toHaveText(['two', 'one', 'three']);

  page = await restartBurl([], workDirectory);
  await expect(tabs(page).getByRole('link')).toHaveText(['two', 'one', 'three']);
});

test('tabs are dragged into a group and out of it, and a group with its tabs', async ({
  openBurl,
  launchBurlAgain,
  workDirectory,
}) => {
  const [one = '', two = '', three = ''] = makeRepositories(workDirectory, 'one', 'two', 'three');
  const page = await openBurl([one]);
  for (const repository of [two, three]) {
    expect(await launchBurlAgain([repository])).toEqual({ exitCode: 0, stderr: '' });
  }
  await expect(tab(page, 'three')).toHaveAttribute('aria-current', 'page');
  await tab(page, 'two').click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Add to new group' }).click();
  await page.keyboard.type('Work');
  await page.keyboard.press('Enter');
  const group = (count: string) => tabs(page).getByRole('button', { name: `Group Work, ${count}` });

  const last = await boxOf(whole(page, 'two'));
  await drag(page, whole(page, 'three'), last.x + last.width * 0.65);
  await page.mouse.up();
  await expect(group('2 tabs')).toBeVisible();

  await drag(page, group('2 tabs'), 0);
  await page.mouse.up();
  await expect(tabs(page).getByRole('link')).toHaveText(['two', 'three', 'one']);
  await expect(group('2 tabs')).toHaveAttribute('aria-expanded', 'true');

  await drag(page, tab(page, 'two'), (await boxOf(tab(page, 'one'))).middle + 5);
  await page.mouse.up();
  await expect(tabs(page).getByRole('link')).toHaveText(['three', 'one', 'two']);
  await expect(group('1 tab')).toBeVisible();

  await tab(page, 'one').click();
  await expect
    .poll(() => savedTabs(workDirectory).map((path) => basename(path)))
    .toEqual(['three', 'one', 'two']);
  await page.reload();
  await expect(group('1 tab')).toBeVisible();
  await expect(tabs(page).getByRole('link')).toHaveText(['three', 'one', 'two']);
});

test('the keyboard moves the open tab, through a group too', async ({
  openBurl,
  launchBurlAgain,
  workDirectory,
}) => {
  const [one = '', two = ''] = makeRepositories(workDirectory, 'one', 'two');
  const page = await openBurl([one]);
  expect(await launchBurlAgain([two])).toEqual({ exitCode: 0, stderr: '' });
  await expect(tab(page, 'two')).toHaveAttribute('aria-current', 'page');

  await page.keyboard.press('Control+Shift+PageUp');
  await expect(tabs(page).getByRole('link')).toHaveText(['two', 'one']);
  await page.keyboard.press('Control+Shift+PageUp');
  await page.keyboard.press('Control+Shift+PageDown');
  await expect(tabs(page).getByRole('link')).toHaveText(['one', 'two']);

  await tab(page, 'one').click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Add to new group' }).click();
  await page.keyboard.press('Escape');
  await page.keyboard.press('Control+Shift+PageUp');
  await expect(tabs(page).getByRole('button', { name: 'Group Blue, 2 tabs' })).toBeVisible();
  await expect(tab(page, 'two')).toHaveAttribute('aria-current', 'page');
});
