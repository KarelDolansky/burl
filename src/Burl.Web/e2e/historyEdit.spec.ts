import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Page } from '@playwright/test';
import { expect, test } from './burl';

function git(repository: string, ...args: string[]): string {
  return execFileSync('git', ['-C', repository, ...args], { encoding: 'utf8' }).trim();
}

function commitFile(repository: string, file: string, content: string, message: string): void {
  writeFileSync(join(repository, file), content);
  git(repository, 'add', file);
  git(repository, 'commit', '--quiet', '-m', message);
}

/** main: Add notes, Add a list, Fix the list, Add a draft, Change notes. */
function repositoryWithCommits(directory: string): string {
  const repository = join(directory, 'rewrite');
  mkdirSync(repository);
  git(repository, 'init', '--quiet', '--initial-branch', 'main');
  git(repository, 'config', 'user.name', 'Alice Example');
  git(repository, 'config', 'user.email', 'alice@example.com');
  commitFile(repository, 'notes.txt', 'first\n', 'Add notes');
  commitFile(repository, 'list.txt', 'one\n', 'Add a list');
  commitFile(repository, 'list.txt', 'one\ntwo\n', 'Fix the list');
  commitFile(repository, 'draft.txt', 'draft\n', 'Add a draft');
  commitFile(repository, 'notes.txt', 'second\n', 'Change notes');
  return repository;
}

/** Opens the dialog for the commits from `commit` to the newest one. */
async function editFrom(page: Page, commit: RegExp) {
  await expect(page.getByText('No changes. The working tree matches HEAD.')).toBeVisible();
  await page.keyboard.press('Control+2');
  await page
    .getByRole('listbox', { name: 'Commits', exact: true })
    .getByRole('option', { name: commit })
    .click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Edit commits from here…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Edit commits of main' });
  await expect(dialog).toBeVisible();
  return dialog;
}

test('squashes, drops, moves and renames commits in one go', async ({ openBurl, workDirectory }) => {
  const repository = repositoryWithCommits(workDirectory);
  const first = git(repository, 'rev-parse', 'HEAD~4');
  const page = await openBurl([repository]);
  const dialog = await editFrom(page, /Add a list/);
  const rewrite = dialog.getByRole('button', { name: 'Rewrite commits' });
  const options = dialog.getByRole('option');
  await expect(options).toHaveCount(4);
  await expect(rewrite).toBeDisabled();

  await expect(options.last()).toHaveAttribute('aria-selected', 'true');
  await page.keyboard.press('ArrowUp');
  await dialog.getByRole('button', { name: 'Squash into the one below' }).click();
  await options.filter({ hasText: 'Add a list' }).click();
  const message = dialog.getByLabel(/^Message of/);
  await expect(message).toHaveValue('Add a list\n\nFix the list');
  await message.fill('Add a list with two entries');

  await options.filter({ hasText: 'Add a draft' }).click();
  await dialog.getByRole('button', { name: 'Drop' }).click();
  await options.filter({ hasText: 'Change notes' }).click();
  await dialog.getByRole('listbox').focus();
  for (let step = 0; step < 3; step++) {
    await page.keyboard.press('Alt+ArrowDown');
  }
  await expect(options.last()).toContainText('Change notes');
  await rewrite.click();

  await expect(dialog).toBeHidden();
  expect(git(repository, 'log', '--format=%s').split('\n')).toEqual([
    'Add a list with two entries',
    'Change notes',
    'Add notes',
  ]);
  expect(git(repository, 'rev-parse', 'HEAD~2')).toBe(first);
  expect(git(repository, 'show', 'HEAD:list.txt')).toBe('one\ntwo');
  expect(git(repository, 'ls-files')).toBe('list.txt\nnotes.txt');
  await expect(
    page.getByRole('listbox', { name: 'Commits', exact: true }).getByRole('option', {
      name: /Add a list with two entries/,
    }),
  ).toBeVisible();
});

test('keeps the edit when git refuses, asks about pushed commits and stops at a conflict', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = repositoryWithCommits(workDirectory);
  const head = git(repository, 'rev-parse', 'HEAD');
  git(repository, 'update-ref', 'refs/remotes/origin/main', 'HEAD~1');
  const page = await openBurl([repository]);
  const dialog = await editFrom(page, /Add a list/);

  await dialog.getByRole('option', { name: /Fix the list/ }).click();
  await dialog.getByRole('button', { name: 'Move down' }).click();
  writeFileSync(join(repository, 'notes.txt'), 'edited\n');
  await dialog.getByRole('button', { name: 'Rewrite commits' }).click();
  const published = page.getByRole('alertdialog', { name: 'Rewrite pushed commits?' });
  await expect(published).toContainText('origin/main');
  await published.getByRole('button', { name: 'Rewrite anyway' }).click();
  await expect(dialog.getByRole('alert')).toContainText('unstaged changes');
  await expect(dialog.getByRole('option').last()).toContainText('Fix the list');
  expect(git(repository, 'rev-parse', 'HEAD')).toBe(head);

  writeFileSync(join(repository, 'notes.txt'), 'second\n');
  await dialog.getByRole('button', { name: 'Rewrite commits' }).click();
  await published.getByRole('button', { name: 'Rewrite anyway' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByRole('button', { name: 'Abort' })).toBeVisible();

  await page.getByRole('button', { name: 'Abort' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Abort' }).click();
  await expect.poll(() => git(repository, 'rev-parse', 'HEAD')).toBe(head);
});

test('says why the edit stopped without a conflict and continues it', async ({ openBurl, workDirectory }) => {
  const repository = repositoryWithCommits(workDirectory);
  git(repository, 'revert', '--no-edit', 'HEAD');
  const page = await openBurl([repository]);
  const dialog = await editFrom(page, /^Change notes/);

  await dialog.getByRole('option', { name: /Revert/ }).click();
  await dialog.getByRole('button', { name: 'Squash into the one below' }).click();
  await dialog.getByRole('button', { name: 'Rewrite commits' }).click();

  await expect(dialog).toBeHidden();
  const stopped = page.getByRole('alert');
  await expect(stopped).toContainText('Stopped without a conflict');
  await expect(stopped).toContainText('would make');
  const banner = page.getByRole('status', { name: 'Operation in progress' });
  await expect(banner).toContainText('No conflicts are left.');
  await banner.getByRole('button', { name: 'Continue' }).click();

  await expect(banner).toBeHidden();
  expect(git(repository, 'rev-list', '--count', 'main')).toBe('5');
  expect(git(repository, 'rev-parse', 'main^{tree}')).toBe(git(repository, 'rev-parse', 'main~1^{tree}'));
});
