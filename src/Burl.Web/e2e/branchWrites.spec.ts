import { execFileSync } from 'node:child_process';
import { appendFileSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Page } from '@playwright/test';
import { expect, test } from './burl';

function git(repository: string, ...args: string[]): string {
  return execFileSync(
    'git',
    ['-C', repository, '-c', 'user.name=Alice Example', '-c', 'user.email=alice@example.com', ...args],
    { encoding: 'utf8' },
  ).trim();
}

async function openBranches(page: Page) {
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+4');
  const list = page.getByRole('listbox', { name: 'Branches, tags, worktrees and submodules' });
  await expect(list.getByRole('option', { name: 'main', exact: true })).toBeVisible();
  return list;
}

test('creates, switches, renames and deletes branches', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  const list = await openBranches(page);

  await page.getByRole('button', { name: 'New branch…' }).click();
  const create = page.getByRole('dialog', { name: 'New branch' });
  await create.getByRole('textbox', { name: 'Branch name' }).fill('feature/new');
  await create.getByRole('button', { name: 'Create' }).click();
  await expect(list.getByRole('option', { name: 'feature/new', exact: true })).toBeVisible();
  await expect.poll(() => git(fixtureRepository, 'symbolic-ref', '--short', 'HEAD')).toBe('feature/new');

  await list.getByRole('option', { name: 'main', exact: true }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Switch to main' }).click();
  await expect.poll(() => git(fixtureRepository, 'symbolic-ref', '--short', 'HEAD')).toBe('main');

  await list.getByRole('option', { name: 'feature/new', exact: true }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Rename…' }).click();
  const rename = page.getByRole('dialog', { name: 'Rename feature/new' });
  await rename.getByRole('textbox', { name: 'Branch name' }).fill('feature/renamed');
  await rename.getByRole('button', { name: 'Rename' }).click();
  await expect(list.getByRole('option', { name: 'feature/renamed', exact: true })).toBeVisible();

  await list.getByRole('option', { name: 'topic/unmerged', exact: true }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Delete…' }).click();
  await page
    .getByRole('alertdialog', { name: 'Delete topic/unmerged?' })
    .getByRole('button', { name: 'Delete' })
    .click();
  const unmerged = page.getByRole('alertdialog', { name: 'topic/unmerged is not merged' });
  await unmerged.getByRole('button', { name: 'Delete anyway' }).click();

  await expect(list.getByRole('option', { name: 'topic/unmerged', exact: true })).toBeHidden();
  expect(git(fixtureRepository, 'branch', '--list', 'topic/unmerged')).toBe('');
});

test('shows why git refused to check out a tag over local changes', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = await openBranches(page);

  await list.getByRole('option', { name: 'v0.1.0', exact: true }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Check out (no branch)' }).click();

  await expect(page.getByRole('alert')).toContainText('would be overwritten');
  expect(git(fixtureRepository, 'symbolic-ref', '--short', 'HEAD')).toBe('main');
});

test('refuses a switch that would overwrite an ignored file and names it', async ({
  openBurl,
  fixtureRepository,
}) => {
  const settings = join(fixtureRepository, 'local.env');
  const other = join(fixtureRepository, '..', 'with-settings');
  git(fixtureRepository, 'worktree', 'add', '--quiet', '-b', 'with-settings', other);
  writeFileSync(join(other, 'local.env'), 'committed\n');
  git(other, 'add', 'local.env');
  git(other, 'commit', '--quiet', '--message', 'Add settings');
  git(fixtureRepository, 'worktree', 'remove', other);
  appendFileSync(join(fixtureRepository, '.git', 'info', 'exclude'), 'local.env\n');
  writeFileSync(settings, 'mine\n');
  const page = await openBurl([fixtureRepository]);
  const list = await openBranches(page);

  await list.getByRole('option', { name: 'with-settings', exact: true }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Switch to with-settings' }).click();

  await expect(page.getByRole('alert')).toContainText("git could overwrite 'local.env'");
  expect(git(fixtureRepository, 'symbolic-ref', '--short', 'HEAD')).toBe('main');
  expect(readFileSync(settings, 'utf8')).toBe('mine\n');
});

test('asks before a switch leaves commits that are on no branch', async ({ openBurl, fixtureRepository }) => {
  git(fixtureRepository, 'reset', '--quiet', '--hard');
  git(fixtureRepository, 'switch', '--quiet', '--detach');
  for (const subject of ['Work', 'More work']) {
    git(fixtureRepository, 'commit', '--quiet', '--allow-empty', '--message', subject);
  }
  const commit = git(fixtureRepository, 'rev-parse', 'HEAD');
  const page = await openBurl([fixtureRepository]);
  const list = await openBranches(page);
  const switchToMain = async () => {
    await list.getByRole('option', { name: 'main', exact: true }).click({ button: 'right' });
    await page.getByRole('menuitem', { name: 'Switch to main' }).click();
  };

  await switchToMain();
  const question = page.getByRole('alertdialog', { name: 'Leave 2 commits behind?' });
  await expect(question).toContainText(
    `${commit.slice(0, 7)} and the commit before it are on no branch or tag.`,
  );
  await question.getByRole('button', { name: 'Cancel' }).click();
  expect(git(fixtureRepository, 'rev-parse', 'HEAD')).toBe(commit);

  await switchToMain();
  await question.getByRole('button', { name: 'Keep them on a branch…' }).click();
  const keep = page.getByRole('dialog', { name: 'Keep the commits on a branch' });
  await keep.getByRole('textbox', { name: 'Branch name' }).fill('kept');
  await keep.getByRole('button', { name: 'Create' }).click();

  await expect.poll(() => git(fixtureRepository, 'rev-parse', '--abbrev-ref', 'HEAD')).toBe('main');
  expect(git(fixtureRepository, 'rev-parse', 'kept')).toBe(commit);
  await expect(list.getByRole('option', { name: 'kept', exact: true })).toBeVisible();
  await expect(question).toBeHidden();
});

test('creates a branch at a commit of the history', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+2');

  const list = page.getByRole('listbox', { name: 'Commits' });
  await list.getByRole('option', { name: /Rename util to helpers/ }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'New branch here…' }).click();
  const create = page.getByRole('dialog', { name: 'New branch' });
  await create.getByRole('textbox', { name: 'Branch name' }).fill('fix/at-rename');
  await create.getByRole('checkbox', { name: 'Switch to the new branch' }).uncheck();
  await create.getByRole('button', { name: 'Create' }).click();

  await expect
    .poll(() => git(fixtureRepository, 'branch', '--list', 'fix/at-rename'))
    .toContain('fix/at-rename');
  expect(git(fixtureRepository, 'log', '-1', '--format=%s', 'fix/at-rename')).toBe('Rename util to helpers');
});

test('switches the branch from the status strip and starts a new one there', async ({
  openBurl,
  fixtureRepository,
}) => {
  git(fixtureRepository, 'update-ref', 'refs/remotes/origin/feature/remote', 'topic/unmerged');
  git(fixtureRepository, 'remote', 'add', 'origin', 'https://example.com/fixture.git');
  git(fixtureRepository, 'stash', '--include-untracked');
  const page = await openBurl([fixtureRepository]);
  const head = () => git(fixtureRepository, 'symbolic-ref', '--short', 'HEAD');
  const picker = page.getByRole('dialog', { name: 'Switch to a branch' });

  await page.getByRole('button', { name: 'main', exact: true }).click();
  await expect(picker.getByRole('option', { name: /^main/ })).toHaveCount(0);
  await picker.getByRole('option', { name: /^topic\/unmerged/ }).click();
  await expect(page.getByRole('button', { name: 'topic/unmerged', exact: true })).toBeVisible();
  expect(head()).toBe('topic/unmerged');

  await page.keyboard.press('Control+b');
  await picker.getByRole('combobox', { name: 'Branch' }).fill('remote');
  await expect(picker.getByRole('option').first()).toContainText('origin/feature/remote');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('button', { name: 'feature/remote', exact: true })).toBeVisible();
  expect(head()).toBe('feature/remote');
  expect(git(fixtureRepository, 'config', 'branch.feature/remote.merge')).toBe('refs/heads/feature/remote');

  await page.keyboard.press('Control+b');
  await picker.getByRole('combobox', { name: 'Branch' }).fill('topic/next');
  await picker.getByRole('option', { name: /New branch topic\/next/ }).click();
  const create = page.getByRole('dialog', { name: 'New branch' });
  await expect(create.getByRole('textbox', { name: 'Branch name' })).toHaveValue('topic/next');
  await create.getByRole('button', { name: 'Create' }).click();
  await expect(page.getByRole('button', { name: 'topic/next', exact: true })).toBeVisible();
  expect(head()).toBe('topic/next');
});
