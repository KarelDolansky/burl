import { execFileSync } from 'node:child_process';
import { chmodSync, readFileSync, truncateSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, savedTabs, test } from './burl';

const gitIn =
  (repository: string) =>
  (...args: string[]) =>
    execFileSync(
      'git',
      ['-C', repository, '-c', 'user.name=Alice Example', '-c', 'user.email=alice@example.com', ...args],
      { encoding: 'utf8' },
    ).trim();

/** Leaves a file as a power failure can: with its length, but only zeros in it. */
function fillWithZeros(file: string): void {
  writeFileSync(file, Buffer.alloc(readFileSync(file).length));
}

/** Leaves the file of an object empty. */
function emptyObject(repository: string, id: string): void {
  const file = join(repository, '.git', 'objects', id.slice(0, 2), id.slice(2));
  chmodSync(file, 0o644);
  truncateSync(file);
}

test('restores what a power failure damaged, and work goes on', async ({ openBurl, fixtureRepository }) => {
  const git = gitIn(fixtureRepository);
  git('config', 'user.name', 'Alice Example');
  git('config', 'user.email', 'alice@example.com');
  git('stash', 'push', '--quiet', '--include-untracked');
  writeFileSync(join(fixtureRepository, 'retries.txt'), 'three\n');
  git('add', 'retries.txt');
  git('commit', '--quiet', '--message', 'Add a retry limit');
  const damaged = ['HEAD', 'HEAD^{tree}', 'HEAD:retries.txt'].map((object) => git('rev-parse', object));
  damaged.forEach((id) => {
    emptyObject(fixtureRepository, id);
  });
  fillWithZeros(join(fixtureRepository, '.git', 'index'));
  const page = await openBurl([fixtureRepository]);

  await page.getByRole('alert').getByRole('button', { name: 'Repair…' }).first().click();
  const plan = page.getByRole('dialog', { name: 'Repair the repository' });
  await expect(plan).toContainText('Burl writes it again from the last commit');
  const restorable = plan.getByRole('list', { name: 'Can be restored' });
  await expect(restorable.getByRole('listitem')).toHaveCount(3);
  await expect(restorable).toContainText('Add a retry limit');
  await expect(restorable).toContainText('retries.txt');
  await plan.getByRole('button', { name: 'Repair', exact: true }).click();

  const result = page.getByRole('dialog', { name: 'The repository is repaired' });
  await result.getByRole('button', { name: 'Check everything' }).click();
  await expect(result).toContainText('git has found everything');
  await result.getByRole('button', { name: 'Close' }).click();
  expect(git('status', '--porcelain')).toBe('');
  expect(damaged.map((id) => git('cat-file', '-t', id))).toEqual(['commit', 'tree', 'blob']);

  await page.getByRole('region', { name: 'Repaired' }).getByRole('button', { name: 'Dismiss' }).click();
  writeFileSync(join(fixtureRepository, 'retries.txt'), 'four\n');
  await page.getByRole('option', { name: /retries\.txt/ }).click();
  await page.keyboard.press('Space');
  await expect.poll(() => git('diff', '--cached', '--name-only')).toBe('retries.txt');
  const message = page.getByRole('region', { name: 'Commit' }).getByRole('textbox');
  await message.fill('Retry once more');
  await message.press('Control+Enter');
  await expect.poll(() => git('log', '-1', '--format=%s')).toBe('Retry once more');
  git('fsck', '--connectivity-only');
});

test('opens a repository whose HEAD was damaged with the branch that was checked out', async ({
  openBurl,
  restartBurl,
  fixtureRepository,
  workDirectory,
}) => {
  const git = gitIn(fixtureRepository);
  const head = join(fixtureRepository, '.git', 'HEAD');
  const branch = git('branch', '--show-current');
  const changes = git('status', '--porcelain');
  git('branch', 'other');
  writeFileSync(head, '');
  const page = await openBurl([fixtureRepository]);

  await page.getByRole('button', { name: 'Repair…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Repair the repository' });
  const choice = dialog.getByRole('combobox', { name: 'Checked out' });
  await expect(choice).toHaveValue(branch);
  await choice.selectOption('other');
  await dialog.getByRole('button', { name: 'Repair', exact: true }).click();
  const notice = page.getByRole('region', { name: 'Repaired' });
  await expect(notice).toContainText('the branch other');
  expect(readFileSync(head, 'utf8')).toBe('ref: refs/heads/other\n');

  await notice.getByRole('button', { name: 'Choose again…' }).click();
  await choice.selectOption(branch);
  await dialog.getByRole('button', { name: 'Repair', exact: true }).click();
  await expect(notice).toContainText(`the branch ${branch}`);
  expect(git('branch', '--show-current')).toBe(branch);
  expect(git('status', '--porcelain')).toBe(changes);
  await page
    .getByRole('dialog', { name: 'Repair the repository' })
    .getByRole('button', { name: 'Close' })
    .click();

  await expect.poll(() => savedTabs(workDirectory)).toEqual([fixtureRepository]);
  writeFileSync(head, '');
  await restartBurl([], workDirectory);
  await page.getByRole('button', { name: 'Repair…' }).click();
  await dialog.getByRole('button', { name: 'Repair', exact: true }).click();
  await expect(notice).toContainText(`the branch ${branch}`);
  await expect(page.getByText('could not be reopened')).toBeHidden();
});
