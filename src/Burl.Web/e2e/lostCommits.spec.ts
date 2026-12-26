import { execFileSync } from 'node:child_process';
import { writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

const gitIn =
  (repository: string) =>
  (...args: string[]) =>
    execFileSync(
      'git',
      ['-C', repository, '-c', 'user.name=Alice Example', '-c', 'user.email=alice@example.com', ...args],
      { encoding: 'utf8' },
    ).trim();

test('brings a commit back that a reset took off the branch', async ({ openBurl, fixtureRepository }) => {
  const git = gitIn(fixtureRepository);
  git('stash', 'push', '--quiet');
  git('commit', '--quiet', '--allow-empty', '--message', 'Add a retry limit');
  const commit = git('rev-parse', 'HEAD');
  git('reset', '--quiet', '--hard', 'HEAD~1');
  const page = await openBurl([fixtureRepository]);

  await page.getByRole('link', { name: 'Branches', exact: true }).click();
  await page.getByRole('button', { name: 'Lost commits…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Lost commits' });
  const row = dialog.getByRole('listitem', { name: 'Add a retry limit' });
  await expect(row).toContainText('reset: moving to HEAD~1');

  await row.getByRole('button', { name: 'Show' }).click();
  await expect(page).toHaveURL(new RegExp(`/history\\?ref=${commit}&commit=${commit}$`));
  await expect(
    page.getByRole('listbox', { name: 'Commits' }).getByRole('option', { selected: true }),
  ).toContainText('Add a retry limit');

  await page.keyboard.press('Control+K');
  const palette = page.getByRole('dialog', { name: 'Commands' });
  await palette.getByRole('combobox').fill('recover lost');
  await palette.getByRole('combobox').press('Enter');
  await row.getByRole('button', { name: 'New branch…' }).click();
  const create = page.getByRole('dialog', { name: 'New branch' });
  await create.getByRole('textbox').fill('rescued');
  await create.getByRole('button', { name: 'Create' }).click();

  await expect.poll(() => git('for-each-ref', '--format=%(objectname)', 'refs/heads/rescued')).toBe(commit);
});

test('goes on from an earlier commit when the current branch was damaged', async ({
  openBurl,
  fixtureRepository,
}) => {
  const git = gitIn(fixtureRepository);
  const branch = git('branch', '--show-current');
  const commit = git('rev-parse', 'HEAD');
  const index = git('ls-files', '--stage');
  const changes = git('status', '--porcelain');
  writeFileSync(join(fixtureRepository, '.git', 'refs', 'heads', branch), '');
  const page = await openBurl([fixtureRepository]);

  await expect(page.getByRole('alert')).toContainText(
    `git cannot read the last commit of the branch '${branch}'`,
  );
  await page.getByRole('button', { name: 'Lost commits…' }).click();
  await page
    .getByRole('dialog', { name: 'Lost commits' })
    .getByRole('listitem')
    .filter({ hasText: commit.slice(0, 7) })
    .getByRole('button', { name: 'New branch…' })
    .click();
  const create = page.getByRole('dialog', { name: 'New branch' });
  await create.getByRole('textbox').fill('rescued');
  await create.getByRole('button', { name: 'Create' }).click();

  await expect(page.getByRole('button', { name: /rescued/ })).toBeVisible();
  await expect(page.getByRole('alert')).toHaveCount(0);
  expect(git('rev-parse', 'HEAD')).toBe(commit);
  expect(git('ls-files', '--stage')).toBe(index);
  expect(git('status', '--porcelain')).toBe(changes);
});
