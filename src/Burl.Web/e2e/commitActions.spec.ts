import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Page } from '@playwright/test';
import { expect, test } from './burl';

function git(repository: string, ...args: string[]): string {
  return execFileSync('git', ['-C', repository, ...args], { encoding: 'utf8' }).trim();
}

function commitFile(repository: string, file: string, content: string, message: string): string {
  writeFileSync(join(repository, file), content);
  git(repository, 'add', file);
  git(repository, 'commit', '--quiet', '-m', message);
  return git(repository, 'rev-parse', 'HEAD');
}

/** main: Add notes, Change notes, Add a list; feature (from Add notes): Add an idea, Rewrite the notes. */
function repositoryWithTwoBranches(directory: string): string {
  const repository = join(directory, 'actions');
  mkdirSync(repository);
  git(repository, 'init', '--quiet', '--initial-branch', 'main');
  git(repository, 'config', 'user.name', 'Alice Example');
  git(repository, 'config', 'user.email', 'alice@example.com');
  commitFile(repository, 'notes.txt', 'first\n', 'Add notes');
  git(repository, 'switch', '--quiet', '--create', 'feature');
  commitFile(repository, 'idea.txt', 'idea\n', 'Add an idea');
  commitFile(repository, 'notes.txt', 'feature\n', 'Rewrite the notes');
  git(repository, 'switch', '--quiet', 'main');
  commitFile(repository, 'notes.txt', 'main\n', 'Change notes');
  commitFile(repository, 'list.txt', 'list\n', 'Add a list');
  return repository;
}

async function openHistory(page: Page) {
  await expect(page.getByText('No changes. The working tree matches HEAD.')).toBeVisible();
  await page.keyboard.press('Control+2');
  const list = page.getByRole('listbox', { name: 'Commits' });
  await expect(list.getByRole('option', { name: /Add notes/ })).toBeVisible();
  return list;
}

async function act(page: Page, commit: RegExp, action: string | RegExp) {
  await page
    .getByRole('listbox', { name: 'Commits' })
    .getByRole('option', { name: commit })
    .first()
    .click({ button: 'right' });
  await page.getByRole('menuitem', { name: action }).click();
}

test('cherry-picks a commit, and reverts it again', async ({ openBurl, workDirectory }) => {
  const repository = repositoryWithTwoBranches(workDirectory);
  const page = await openBurl([repository]);
  await openHistory(page);

  await act(page, /Add an idea/, 'Cherry-pick onto main…');
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cherry-pick' }).click();
  await expect.poll(() => git(repository, 'log', '-1', '--format=%s', 'main')).toBe('Add an idea');
  expect(git(repository, 'show', 'HEAD:idea.txt')).toBe('idea');

  await expect(page.getByRole('option', { name: /Add an idea/ })).toHaveCount(2);
  await act(page, /Add an idea/, 'Revert…');
  await page.getByRole('alertdialog').getByRole('button', { name: 'Revert' }).click();
  await expect.poll(() => git(repository, 'log', '-1', '--format=%s', 'main')).toBe('Revert "Add an idea"');
});

test('concludes a cherry-pick that stopped at a conflict with a commit', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = repositoryWithTwoBranches(workDirectory);
  const page = await openBurl([repository]);
  await openHistory(page);

  await act(page, /Rewrite the notes/, 'Cherry-pick onto main…');
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cherry-pick' }).click();
  const banner = page.getByRole('status', { name: 'Operation in progress' });
  await expect(banner).toContainText('Cherry-picking');
  await expect(banner.getByRole('button', { name: 'Abort cherry-pick' })).toBeVisible();

  await page.keyboard.press('Control+1');
  writeFileSync(join(repository, 'notes.txt'), 'main and feature\n');
  await page.getByRole('button', { name: 'Mark all conflicts as resolved' }).click();
  await expect(page.getByRole('textbox', { name: 'Commit message' })).toHaveValue('Rewrite the notes');
  await page.getByRole('button', { name: 'Commit cherry-pick' }).click();

  await expect(banner).toBeHidden();
  expect(git(repository, 'log', '-1', '--format=%s')).toBe('Rewrite the notes');
  expect(git(repository, 'show', 'HEAD:notes.txt')).toBe('main and feature');
});

test('resets the branch, asking about commits that are pushed', async ({ openBurl, workDirectory }) => {
  const repository = repositoryWithTwoBranches(workDirectory);
  const changed = git(repository, 'rev-parse', 'main~1');
  git(repository, 'update-ref', 'refs/remotes/origin/main', changed);
  const page = await openBurl([repository]);
  await openHistory(page);

  await act(page, /Change notes/, 'Reset main to this commit…');
  await page.getByRole('alertdialog').getByRole('button', { name: 'Reset' }).click();
  await expect.poll(() => git(repository, 'rev-parse', 'main')).toBe(changed);
  expect(git(repository, 'status', '--porcelain')).toBe('?? list.txt');

  await expect(page.getByRole('option', { name: /Add a list/ })).toBeHidden();
  await act(page, /Add notes/, 'Reset main to this commit…');
  const dialog = page.getByRole('alertdialog');
  await dialog.getByRole('radio', { name: /Drop the changes/ }).check();
  await dialog.getByRole('button', { name: 'Reset' }).click();
  const pushed = page.getByRole('alertdialog', { name: 'Take pushed commits off the branch?' });
  await expect(pushed).toContainText('origin/main');
  expect(git(repository, 'rev-parse', 'main')).toBe(changed);
  await pushed.getByRole('button', { name: 'Reset anyway' }).click();

  await expect.poll(() => git(repository, 'log', '-1', '--format=%s', 'main')).toBe('Add notes');
  expect(git(repository, 'show', 'HEAD:notes.txt')).toBe('first');
  expect(git(repository, 'status', '--porcelain')).toBe('?? list.txt');
});

test('moves only the branch that the question named', async ({ openBurl, workDirectory }) => {
  const repository = repositoryWithTwoBranches(workDirectory);
  const main = git(repository, 'rev-parse', 'main');
  const page = await openBurl([repository]);
  await openHistory(page);
  await act(page, /Add notes/, 'Reset main to this commit…');
  const dialog = page.getByRole('alertdialog', { name: /Reset main to/ });
  await expect(dialog).toBeVisible();

  git(repository, 'switch', '--quiet', '--create', 'topic');
  await dialog.getByRole('button', { name: 'Reset' }).click();

  await expect(page.getByRole('alert')).toContainText(
    "it was meant for the branch 'main', but 'topic' is checked out now",
  );
  expect(git(repository, 'rev-parse', 'main', 'topic').split('\n')).toEqual([main, main]);
});

test('tags a commit and deletes the tag', async ({ openBurl, workDirectory }) => {
  const repository = repositoryWithTwoBranches(workDirectory);
  const page = await openBurl([repository]);
  const list = await openHistory(page);

  await act(page, /Change notes/, 'New tag here…');
  const dialog = page.getByRole('dialog', { name: 'New tag' });
  await dialog.getByRole('textbox', { name: 'Tag name' }).fill('v1.0');
  await dialog.getByRole('textbox', { name: /^Message/ }).fill('Version 1.0');
  await dialog.getByRole('button', { name: 'Create' }).click();

  await expect(list.getByRole('option', { name: /Change notes.*v1\.0/ })).toBeVisible();
  expect(git(repository, 'cat-file', '-t', 'v1.0')).toBe('tag');
  expect(git(repository, 'rev-parse', 'v1.0^{commit}')).toBe(git(repository, 'rev-parse', 'main~1'));

  await act(page, /Change notes/, 'Delete the tag v1.0…');
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
  await expect.poll(() => git(repository, 'tag', '--list')).toBe('');
});
