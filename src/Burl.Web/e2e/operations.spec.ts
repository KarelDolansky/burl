import type { Page } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

function git(repository: string, ...args: string[]): string {
  return execFileSync('git', ['-C', repository, ...args], { encoding: 'utf8' }).trim();
}

function commitFile(repository: string, content: string, message: string): void {
  writeFileSync(join(repository, 'notes.txt'), content);
  git(repository, 'add', 'notes.txt');
  git(repository, 'commit', '--quiet', '-m', message);
}

/** A repository whose branches main and feature both changed the same line of notes.txt; `checkedOut` is HEAD. */
function conflictingRepository(directory: string, checkedOut: 'main' | 'feature'): string {
  const repository = join(directory, 'conflicts');
  mkdirSync(repository);
  git(repository, 'init', '--quiet', '--initial-branch', 'main');
  git(repository, 'config', 'user.name', 'Alice Example');
  git(repository, 'config', 'user.email', 'alice@example.com');
  commitFile(repository, 'first line\n', 'Add notes');
  git(repository, 'switch', '--quiet', '--create', 'feature');
  commitFile(repository, 'feature line\n', 'Change notes on feature');
  git(repository, 'switch', '--quiet', 'main');
  commitFile(repository, 'main line\n', 'Change notes on main');
  git(repository, 'switch', '--quiet', checkedOut);
  return repository;
}

async function startFromBranches(page: Page, branch: string, action: string, confirm: string) {
  await page.keyboard.press('Control+4');
  const list = page.getByRole('listbox', { name: 'Branches, tags, worktrees and submodules' });
  await list.getByRole('option', { name: branch, exact: true }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: action }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: confirm }).click();
}

test('merges a branch, resolves the conflict with the incoming version and commits the merge', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = conflictingRepository(workDirectory, 'main');
  const page = await openBurl([repository]);
  await expect(page.getByText('No changes. The working tree matches HEAD.')).toBeVisible();

  await startFromBranches(page, 'feature', 'Merge feature into main…', 'Merge');
  const banner = page.getByRole('status', { name: 'Operation in progress' });
  await expect(banner).toContainText('Merging');
  await expect(banner).toContainText('1 file has conflicts');

  await page.keyboard.press('Control+1');
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /notes\.txt/ }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Use the incoming version…' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Replace' }).click();
  await expect(() => {
    expect(readFileSync(join(repository, 'notes.txt'), 'utf8').replaceAll('\r\n', '\n')).toBe(
      'feature line\n',
    );
  }).toPass();
  const replaced = page.getByRole('status').filter({ hasText: 'Replaced 1 file with one side.' });
  await replaced.getByRole('button', { name: 'Undo' }).click();
  // The file is missing for a moment, which ends a poll.
  await expect(() => {
    expect(readFileSync(join(repository, 'notes.txt'), 'utf8')).toContain('<<<<<<<');
  }).toPass();
  await expect(replaced).toBeHidden();
  await list.getByRole('option', { name: /notes\.txt/ }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Use the incoming version…' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Replace' }).click();
  await expect(replaced).toBeVisible();

  await list.getByRole('button', { name: 'Mark all conflicts as resolved' }).click();
  await expect(banner).toContainText('No conflicts are left');
  await expect(page.getByRole('textbox', { name: 'Commit message' })).toHaveValue("Merge branch 'feature'");
  await page.getByRole('button', { name: 'Commit merge' }).click();

  await expect(banner).toBeHidden();
  expect(git(repository, 'log', '-1', '--format=%P').split(' ')).toHaveLength(2);
  expect(git(repository, 'show', 'HEAD:notes.txt')).toBe('feature line');
});

test('merges nothing when another branch was checked out while the question was open', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = conflictingRepository(workDirectory, 'main');
  git(repository, 'branch', 'other');
  const page = await openBurl([repository]);
  await expect(page.getByText('No changes. The working tree matches HEAD.')).toBeVisible();
  await page.keyboard.press('Control+4');
  const list = page.getByRole('listbox', { name: 'Branches, tags, worktrees and submodules' });
  await list.getByRole('option', { name: 'feature', exact: true }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Merge feature into main…' }).click();
  const question = page.getByRole('alertdialog', { name: 'Merge feature into main?' });
  await expect(question).toBeVisible();
  const before = git(repository, 'rev-parse', 'main', 'other');

  git(repository, 'switch', '--quiet', 'other');
  await question.getByRole('button', { name: 'Merge' }).click();

  await expect(page.getByRole('alert').filter({ hasText: "meant for the branch 'main'" })).toBeVisible();
  expect(git(repository, 'rev-parse', 'main', 'other')).toBe(before);
  expect(git(repository, 'status', '--porcelain')).toBe('');
});

test('rebases a branch, asks about conflict markers left and continues once resolved', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = conflictingRepository(workDirectory, 'feature');
  const page = await openBurl([repository]);
  await expect(page.getByText('No changes. The working tree matches HEAD.')).toBeVisible();

  await startFromBranches(page, 'main', 'Rebase feature onto main…', 'Rebase');
  const banner = page.getByRole('status', { name: 'Operation in progress' });
  await expect(banner).toContainText(/Rebasing feature onto [0-9a-f]{7} – commit 1 of 1/);
  await expect(banner.getByRole('button', { name: 'Continue' })).toBeDisabled();

  await page.keyboard.press('Control+1');
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /notes\.txt/ }).click();
  await page.keyboard.press('Space');
  const markers = page.getByRole('alertdialog', { name: 'Conflict markers are left' });
  await expect(markers).toContainText('notes.txt');
  await markers.getByRole('button', { name: 'Cancel' }).click();

  writeFileSync(join(repository, 'notes.txt'), 'main and feature line\n');
  await list.getByRole('option', { name: /notes\.txt/ }).hover();
  await list.getByRole('button', { name: 'Mark notes.txt as resolved' }).click();
  await banner.getByRole('button', { name: 'Continue' }).click();

  await expect(banner).toBeHidden();
  expect(git(repository, 'log', '--format=%s', 'main..feature')).toBe('Change notes on feature');
  expect(git(repository, 'merge-base', 'main', 'feature')).toBe(git(repository, 'rev-parse', 'main'));
  expect(git(repository, 'show', 'HEAD:notes.txt')).toBe('main and feature line');
});

test('aborts a merge after confirming, and brings back what was resolved', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = conflictingRepository(workDirectory, 'main');
  const head = git(repository, 'rev-parse', 'HEAD');
  const page = await openBurl([repository]);
  await expect(page.getByText('No changes. The working tree matches HEAD.')).toBeVisible();

  await startFromBranches(page, 'feature', 'Merge feature into main…', 'Merge');
  const banner = page.getByRole('status', { name: 'Operation in progress' });
  await expect(banner).toBeVisible();
  writeFileSync(join(repository, 'notes.txt'), 'main and feature line\n');
  await banner.getByRole('button', { name: 'Abort merge' }).click();
  await page
    .getByRole('alertdialog', { name: 'Abort the merge?' })
    .getByRole('button', { name: 'Abort' })
    .click();

  await expect(banner).toBeHidden();
  expect(git(repository, 'status', '--porcelain')).toBe('');
  expect(git(repository, 'rev-parse', 'HEAD')).toBe(head);

  await page.keyboard.press('Control+1');
  await page.getByRole('button', { name: 'Discarded…' }).click();
  const row = page
    .getByRole('dialog', { name: 'Discarded changes' })
    .getByRole('listitem', { name: 'notes.txt' });
  await expect(row).toContainText('replaced when an operation was aborted');
  await row.getByRole('button', { name: 'Restore' }).click();
  await expect(() => {
    expect(readFileSync(join(repository, 'notes.txt'), 'utf8')).toBe('main and feature line\n');
  }).toPass();
});

test('goes on with a cherry-pick of several commits that stopped in a terminal', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = conflictingRepository(workDirectory, 'feature');
  writeFileSync(join(repository, 'added.txt'), 'new\n');
  git(repository, 'add', 'added.txt');
  git(repository, 'commit', '--quiet', '-m', 'Add a file');
  git(repository, 'switch', '--quiet', 'main');
  expect(() => git(repository, 'cherry-pick', 'feature~1', 'feature')).toThrow();
  const page = await openBurl([repository]);
  const banner = page.getByRole('status', { name: 'Operation in progress' });
  await expect(banner).toContainText('then 1 more commit.');

  writeFileSync(join(repository, 'notes.txt'), 'both lines\n');
  git(repository, 'add', 'notes.txt');
  await page.keyboard.press('Control+1');
  await page.getByRole('button', { name: 'Commit cherry-pick' }).click();
  await expect(banner).toContainText('Cherry-picking: 1 commit left.');
  await banner.getByRole('button', { name: 'Continue' }).click();

  await expect(banner).toBeHidden();
  expect(git(repository, 'log', '-2', '--format=%s').split('\n')).toEqual([
    'Add a file',
    'Change notes on feature',
  ]);
});

test('says when local changes conflict after a rebase that put them aside', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = conflictingRepository(workDirectory, 'main');
  git(repository, 'switch', '--quiet', '--create', 'topic', 'main~1');
  git(repository, 'config', 'rebase.autoStash', 'true');
  writeFileSync(join(repository, 'notes.txt'), 'local line\n');
  const page = await openBurl([repository]);
  await expect(page.getByRole('option', { name: /notes\.txt/ })).toBeVisible();

  await startFromBranches(page, 'main', 'Rebase topic onto main…', 'Rebase');

  await expect(page.getByRole('status', { name: 'Conflicts' })).toContainText('1 file has conflicts.');
  expect(git(repository, 'stash', 'list')).toContain('autostash');
});
