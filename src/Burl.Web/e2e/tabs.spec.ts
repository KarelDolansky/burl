import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import type { Page } from '@playwright/test';
import { expect, test } from './burl';

function git(directory: string, ...args: string[]): string {
  return execFileSync(
    'git',
    ['-C', directory, '-c', 'user.name=Alice Example', '-c', 'user.email=alice@example.com', ...args],
    { encoding: 'utf8' },
  ).trim();
}

/** A copy of the fixture beside it: both have the same changed files. */
function copyRepository(repository: string, name: string): string {
  const copy = join(dirname(repository), name);
  execFileSync('git', ['clone', '--quiet', repository, copy]);
  git(copy, 'remote', 'remove', 'origin');
  writeFileSync(join(copy, 'README.md'), readFileSync(join(repository, 'README.md')));
  return copy;
}

function tab(page: Page, name: string) {
  return page.getByRole('navigation', { name: 'Repositories' }).getByRole('link', { name, exact: true });
}

test('a question keeps its repository: the tab cannot be switched while it is open', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const second = copyRepository(fixtureRepository, 'second');
  const edited = readFileSync(join(second, 'README.md'), 'utf8');
  const page = await openBurl([fixtureRepository]);
  expect(await launchBurlAgain([second])).toEqual({ exitCode: 0, stderr: '' });
  await expect(tab(page, 'second')).toHaveAttribute('aria-current', 'page');
  await tab(page, 'fixture').click();

  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Delete');
  const dialog = page.getByRole('alertdialog', { name: 'Discard changes?' });
  await expect(dialog).toBeVisible();
  await page.keyboard.press('Control+Tab');
  await expect(tab(page, 'fixture')).toHaveAttribute('aria-current', 'page');
  await dialog.getByRole('button', { name: 'Discard' }).click();

  await expect.poll(() => git(fixtureRepository, 'diff', '--name-only', '--', 'README.md')).toBe('');
  expect(readFileSync(join(second, 'README.md'), 'utf8')).toBe(edited);
});

test('the undo of a discard stays with its repository when the view or the tab is left', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const second = copyRepository(fixtureRepository, 'second');
  const readme = join(fixtureRepository, 'README.md');
  const edited = readFileSync(readme, 'utf8');
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Delete');
  await page
    .getByRole('alertdialog', { name: 'Discard changes?' })
    .getByRole('button', { name: 'Discard' })
    .click();
  const undo = page.getByRole('status').filter({ hasText: 'Discarded the changes of 1 file.' });
  await expect(undo).toBeVisible();

  expect(await launchBurlAgain([second])).toEqual({ exitCode: 0, stderr: '' });
  await expect(tab(page, 'second')).toHaveAttribute('aria-current', 'page');
  await expect(list.getByRole('option', { name: /README\.md/ })).toBeVisible();
  await expect(undo).toBeHidden();

  await tab(page, 'fixture').click();
  await expect(undo).toBeVisible();
  await page.keyboard.press('Control+2');
  await expect(page.getByRole('listbox', { name: 'Commits' })).toBeVisible();
  await page.keyboard.press('Control+1');
  await undo.getByRole('button', { name: 'Undo' }).click();

  await expect(undo).toBeHidden();
  expect(readFileSync(readme, 'utf8')).toBe(edited);
});

test('a key pressed right after a click on a tab works in that tab', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const second = copyRepository(fixtureRepository, 'second');
  const page = await openBurl([fixtureRepository]);
  expect(await launchBurlAgain([second])).toEqual({ exitCode: 0, stderr: '' });
  await expect(tab(page, 'second')).toHaveAttribute('aria-current', 'page');

  for (const [key, view] of [
    ['Control+2', 'history'],
    ['Control+4', 'branches'],
    ['Control+5', 'stashes'],
    ['Control+1', 'changes'],
  ] as const) {
    for (const name of ['fixture', 'second']) {
      await tab(page, name).click();
      await page.keyboard.press(key);
      await expect(tab(page, name)).toHaveAttribute('aria-current', 'page');
      await expect(page).toHaveURL(new RegExp(`/${view}(\\?|$)`));
    }
  }

  await tab(page, 'fixture').click();
  await page.keyboard.press('Control+w');
  await expect(tab(page, 'fixture')).toHaveCount(0);
  await expect(tab(page, 'second')).toBeVisible();
});

test('the middle mouse button closes a tab, and opens no other page', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const second = copyRepository(fixtureRepository, 'second');
  const page = await openBurl([fixtureRepository]);
  expect(await launchBurlAgain([second])).toEqual({ exitCode: 0, stderr: '' });
  await expect(tab(page, 'second')).toHaveAttribute('aria-current', 'page');

  await tab(page, 'fixture').click({ button: 'middle' });

  await expect(tab(page, 'fixture')).toHaveCount(0);
  await expect(tab(page, 'second')).toHaveAttribute('aria-current', 'page');
  expect(page.context().pages()).toHaveLength(1);

  await page.keyboard.press('Control+Shift+T');
  await expect(tab(page, 'fixture')).toHaveAttribute('aria-current', 'page');
});
