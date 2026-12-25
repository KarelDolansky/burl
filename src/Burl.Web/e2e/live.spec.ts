import { execFileSync } from 'node:child_process';
import { appendFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Page } from '@playwright/test';
import { expect, test } from './burl';

/** Sixty numbered lines, of which some are other ones. */
function numbered(changes: Record<number, string> = {}): string {
  return Array.from(
    { length: 60 },
    (_, index) => `${changes[index + 1] ?? `line ${String(index + 1)}`}\n`,
  ).join('');
}

/** Shows the unstaged change of a long file, whose unchanged lines are collapsed. */
async function openLongFile(openBurl: (args: string[]) => Promise<Page>, repository: string) {
  const file = join(repository, 'long.txt');
  writeFileSync(file, numbered());
  execFileSync('git', ['add', 'long.txt'], { cwd: repository });
  writeFileSync(file, numbered({ 10: 'ten' }));
  const page = await openBurl([repository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /long\.txt/ })
    .last()
    .click();
  await expect(page.getByTestId('diff-new').locator('.burl-collapsed-bar')).toHaveCount(2);
  return { page, file };
}

/** Keeps the answers to these requests back until the returned function is called. */
async function hold(page: Page, url: RegExp): Promise<() => void> {
  let release: () => void = () => undefined;
  const released = new Promise<void>((resolve) => {
    release = resolve;
  });
  await page.route(url, async (route) => {
    const response = await route.fetch();
    await released;
    await route.fulfill({ response });
  });
  return release;
}

test('shows a change made by another program in the list and in the open diff', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /README\.md/ }).click();
  await expect(page.getByTestId('diff-new')).toContainText('Work in progress.');

  appendFileSync(join(fixtureRepository, 'README.md'), 'Edited elsewhere.\n');
  writeFileSync(join(fixtureRepository, 'scratch.md'), 'A new note.\n');

  await expect(page.getByTestId('diff-new')).toContainText('Edited elsewhere.');
  await expect(list.getByText(/^Untracked\s*2$/)).toBeVisible();
});

test('shows a file that another program shortened before its changes are known', async ({
  openBurl,
  fixtureRepository,
}) => {
  const { page, file } = await openLongFile(openBurl, fixtureRepository);
  const release = await hold(page, /\/diff\/hunks\?.*path=long\.txt/);

  writeFileSync(file, 'line 1\nshort\n');

  const editor = page.getByTestId('diff-new');
  await expect(editor).toContainText('short');
  release();
  await expect(page.getByTestId('diff-ribbons').locator('[data-kind="modified"]')).toHaveCount(1);
  await expect(editor.locator('.burl-collapsed-bar')).toHaveCount(0);
  await expect(page.getByTestId('diff-old')).toContainText('line 2');
});

test('shows the lines around a new change on both sides', async ({ openBurl, fixtureRepository }) => {
  const { page, file } = await openLongFile(openBurl, fixtureRepository);
  await expect(page.getByTestId('diff-old')).not.toContainText('line 15');

  writeFileSync(file, numbered({ 10: 'ten', 12: 'twelve' }));

  await expect(page.getByTestId('diff-new')).toContainText('twelve');
  await expect(page.getByTestId('diff-new')).toContainText('line 15');
  await expect(page.getByTestId('diff-old')).toContainText('line 15');
  await expect(page.getByTestId('diff-old').locator('.burl-collapsed-bar')).toHaveCount(2);
  await expect(page.getByTestId('diff-old')).not.toContainText('line 17');
});

test('collapses unchanged lines when the changes are known before the new text', async ({
  openBurl,
  fixtureRepository,
}) => {
  const { page, file } = await openLongFile(openBurl, fixtureRepository);
  const release = await hold(page, /\/file\?.*path=long\.txt/);
  const hunks = page.waitForResponse(/\/diff\/hunks\?.*path=long\.txt/);

  writeFileSync(file, `${'new\n'.repeat(5)}${numbered({ 10: 'ten' })}`);
  await hunks;
  await page.waitForTimeout(300);
  release();

  const editor = page.getByTestId('diff-new');
  await expect(editor).toContainText('new');
  await expect(editor).toContainText('line 14');
  await expect(editor.locator('.burl-collapsed-bar')).toHaveCount(1);
  await expect(editor).not.toContainText('line 16');
});

test('shows a change made before the live updates started', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list).toBeVisible();

  let start: () => void = () => undefined;
  const started = new Promise<void>((resolve) => {
    start = resolve;
  });
  await page.route(/\/api\/repos\/\w+\/events$/, async (route) => {
    await started;
    await route.continue();
  });
  await page.reload();
  await expect(list.getByText(/^Untracked\s*1$/)).toBeVisible();

  writeFileSync(join(fixtureRepository, 'scratch.md'), 'A new note.\n');
  start();

  await expect(list.getByText(/^Untracked\s*2$/)).toBeVisible();
});

test('follows a branch switch made on the command line', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  execFileSync('git', ['switch', '--quiet', '-c', 'topic/live'], { cwd: fixtureRepository });

  await expect(page.getByRole('button', { name: 'topic/live' })).toBeVisible();
});

test('switching between views reads nothing again until something changes', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const views = page.getByRole('navigation', { name: 'Views' });
  const changes = page.getByRole('listbox', { name: 'Changed files' });
  const commits = page.getByRole('listbox', { name: 'Commits' });
  await expect(changes.getByText(/^Untracked\s*1$/)).toBeVisible();
  const reads: string[] = [];
  page.on('request', (request) => {
    if (/\/(status|refs|log|stashes)(\?|$)/.test(request.url())) {
      reads.push(request.url());
    }
  });

  await expect
    .poll(async () => {
      reads.length = 0;
      await views.getByRole('link', { name: 'History' }).click();
      await expect(commits.getByRole('option').first()).toBeVisible();
      await views.getByRole('link', { name: 'Changes' }).click();
      await expect(changes).toBeVisible();
      return reads;
    })
    .toEqual([]);

  writeFileSync(join(fixtureRepository, 'scratch.md'), 'A new note.\n');
  await expect(changes.getByText(/^Untracked\s*2$/)).toBeVisible();
  expect(reads).not.toEqual([]);
});
