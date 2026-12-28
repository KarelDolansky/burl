import type { Page } from '@playwright/test';
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

function git(repository: string, ...args: string[]): string {
  return execFileSync('git', ['-C', repository, ...args], { encoding: 'utf8' }).trim();
}

function lines(changes: Record<number, string>): string {
  return Array.from({ length: 60 }, (_, index) => changes[index + 1] ?? `line ${String(index + 1)}\n`).join(
    '',
  );
}

/** A repository stopped in a merge of three versions of notes.txt. */
function stoppedMergeOf(directory: string, base: string, topic: string, main: string): string {
  const repository = join(directory, 'conflicts');
  mkdirSync(repository);
  git(repository, 'init', '--quiet', '--initial-branch', 'main');
  git(repository, 'config', 'user.name', 'Alice Example');
  git(repository, 'config', 'user.email', 'alice@example.com');
  git(repository, 'config', 'core.autocrlf', 'false');
  const commit = (content: string, message: string) => {
    writeFileSync(join(repository, 'notes.txt'), content);
    git(repository, 'add', 'notes.txt');
    git(repository, 'commit', '--quiet', '-m', message);
  };
  commit(base, 'Add notes');
  git(repository, 'switch', '--quiet', '--create', 'topic');
  commit(topic, 'Change on topic');
  git(repository, 'switch', '--quiet', 'main');
  commit(main, 'Change on main');
  const merge = spawnSync('git', ['-C', repository, 'merge', '--quiet', 'topic']);
  expect(merge.status).toBe(1);
  return repository;
}

/** A repository stopped in a merge with two conflicts and a clean change of each side in notes.txt. */
const stoppedMerge = (directory: string) =>
  stoppedMergeOf(
    directory,
    lines({}),
    lines({ 5: 'five of topic\n', 10: 'ten of topic\n', 50: 'fifty of topic\n' }),
    lines({ 10: 'ten of main\n', 30: 'thirty of main\n', 50: 'fifty of main\n' }),
  );

async function openConflict(page: Page, count = 2) {
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /notes\.txt/ }).click();
  const view = page.getByRole('region', { name: 'Conflicts of notes.txt' });
  await expect(view.getByText(`Conflict 1 of ${String(count)}`)).toBeVisible();
  return view;
}

test('resolves conflicts with the sides in the merge view and marks the file as resolved', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = stoppedMerge(workDirectory);
  const page = await openBurl([repository]);
  const view = await openConflict(page);
  await expect(view.getByTestId('merge-head')).toContainText('ten of main');
  await expect(view.getByTestId('merge-incoming')).toContainText('ten of topic');
  await expect(view.getByText('Incoming: topic')).toBeVisible();
  await expect(view.getByRole('button', { name: 'Mark as resolved' })).toBeDisabled();

  await view.getByRole('button', { name: 'Resolve conflict 1 with HEAD' }).click();
  await expect(view.getByText('Conflict 1 of 1')).toBeVisible();
  await expect(view.getByTestId('merge-result')).not.toContainText('ten of topic');

  await page.keyboard.press('F7');
  await expect(view.getByTestId('merge-result')).toContainText('fifty of topic');
  await view.getByRole('button', { name: 'Take both' }).click();
  await expect(view.getByText('No conflicts left')).toBeVisible();

  await view.getByRole('button', { name: 'Save and mark as resolved' }).click();
  await expect.poll(() => git(repository, 'ls-files', '--unmerged')).toBe('');
  const resolved = lines({
    5: 'five of topic\n',
    10: 'ten of main\n',
    30: 'thirty of main\n',
    50: 'fifty of main\nfifty of topic\n',
  });
  expect(readFileSync(join(repository, 'notes.txt'), 'utf8')).toBe(resolved);
  expect(`${git(repository, 'show', ':notes.txt')}\n`).toBe(resolved);
});

test('takes a clean change back, undoes a resolution and shows the file against HEAD', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = stoppedMerge(workDirectory);
  const page = await openBurl([repository]);
  const view = await openConflict(page);

  await view.getByRole('button', { name: 'Take change 1 from HEAD' }).click();
  await expect(view.getByTestId('merge-result')).not.toContainText('five of topic');
  await view.getByRole('button', { name: 'Take incoming' }).click();
  await expect(view.getByText('Conflict 1 of 1')).toBeVisible();
  await page.keyboard.press('ControlOrMeta+z');
  await expect(view.getByText('Conflict 1 of 2')).toBeVisible();

  await page.keyboard.press('ControlOrMeta+s');
  await expect(() => {
    expect(readFileSync(join(repository, 'notes.txt'), 'utf8')).toMatch(
      /^line 5\n[^]*<<<<<<< HEAD\nten of main\n=======\nten of topic\n>>>>>>> topic\n/m,
    );
  }).toPass();

  await view.getByRole('button', { name: 'Diff with HEAD' }).click();
  await expect(page.getByTestId('diff-new')).toContainText('<<<<<<< HEAD');
  await page.getByRole('button', { name: 'Merge view' }).click();
  await expect(view.getByText('Conflict 1 of 2')).toBeVisible();
});

test('typing goes on while the file is being saved', async ({ openBurl, workDirectory }) => {
  const repository = stoppedMerge(workDirectory);
  const page = await openBurl([repository]);
  const view = await openConflict(page);
  await page.route(/\/file\?/, async (route) => {
    if (route.request().method() === 'PUT') {
      await new Promise((resolve) => setTimeout(resolve, 600));
    }
    await route.fallback();
  });

  await view.getByTestId('merge-result').locator('.view-lines').click();
  await page.keyboard.press('ControlOrMeta+Home');
  await page.keyboard.type('one ');
  await page.keyboard.press('ControlOrMeta+s');
  await expect(view.getByRole('button', { name: 'Saving…' })).toBeVisible();
  await page.keyboard.type('two ');
  await page.keyboard.press('ControlOrMeta+s');

  await expect(() => {
    expect(readFileSync(join(repository, 'notes.txt'), 'utf8')).toMatch(/^one two line 1\n/);
  }).toPass();
  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);
});

test('says that a side deleted the file, deletes it on request and shows what the other side changed', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = stoppedMerge(workDirectory);
  git(repository, 'merge', '--abort');
  git(repository, 'switch', '--quiet', 'topic');
  git(repository, 'rm', '--quiet', 'notes.txt');
  git(repository, 'commit', '--quiet', '-m', 'Delete the notes');
  git(repository, 'switch', '--quiet', 'main');
  expect(spawnSync('git', ['-C', repository, 'merge', '--quiet', 'topic']).status).toBe(1);

  const page = await openBurl([repository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /notes\.txt/ }).click();
  const conflict = page.getByRole('note', { name: 'Conflict' });
  await expect(conflict).toContainText('The incoming version deleted this file, HEAD changed it.');
  await expect(page.getByTestId('diff-old')).toContainText('line 10');
  await expect(page.getByTestId('diff-new')).toContainText('ten of main');

  await conflict.getByRole('button', { name: 'Delete the file as in the incoming version…' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
  await expect(conflict).toContainText('The working tree does not have it.');
  expect(existsSync(join(repository, 'notes.txt'))).toBe(false);
  expect(git(repository, 'status', '--porcelain')).toBe('UD notes.txt');

  await conflict.getByRole('button', { name: 'Mark as resolved' }).click();
  await expect.poll(() => git(repository, 'status', '--porcelain')).toBe('D  notes.txt');
});

test('takes a side whose title is underlined like a conflict marker, but not once the conflict was edited', async ({
  openBurl,
  workDirectory,
}) => {
  const repository = stoppedMergeOf(workDirectory, 'old\n', 'topic\n', 'Changes\n=======\none\n');
  const page = await openBurl([repository]);
  const view = await openConflict(page, 1);
  const takeHead = view.getByRole('button', { name: 'Take HEAD' });
  await expect(takeHead).toBeEnabled();

  await view.getByTestId('merge-result').getByText('one', { exact: true }).click();
  await page.keyboard.type('x');

  await expect(takeHead).toBeDisabled();
  await expect(takeHead).toHaveAttribute('title', /look like its markers/);
  await expect(view.getByRole('button', { name: 'Resolve conflict 1 with HEAD' })).toBeDisabled();

  await page.keyboard.press('ControlOrMeta+z');
  await takeHead.click();
  await view.getByRole('button', { name: 'Save and mark as resolved' }).click();

  await expect.poll(() => git(repository, 'ls-files', '--unmerged')).toBe('');
  expect(readFileSync(join(repository, 'notes.txt'), 'utf8')).toBe('Changes\n=======\none\n');
});
