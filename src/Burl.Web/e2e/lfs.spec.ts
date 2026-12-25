import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

const rows = Array.from({ length: 30 }, (_, index) => `row ${String(index + 1)}`);

/** A repository with a file stored by Git LFS, as git-lfs leaves it, and an edit of it that is not staged. */
function makeLfsRepository(workDirectory: string): string {
  const repository = join(workDirectory, 'lfs');
  const git = (...args: string[]) => {
    execFileSync('git', args, {
      cwd: repository,
      env: {
        ...process.env,
        GIT_CONFIG_NOSYSTEM: '1',
        GIT_AUTHOR_NAME: 'Alice Example',
        GIT_AUTHOR_EMAIL: 'alice@example.com',
        GIT_COMMITTER_NAME: 'Alice Example',
        GIT_COMMITTER_EMAIL: 'alice@example.com',
      },
    });
  };
  const content = `${rows.join('\n')}\n`;
  const oid = createHash('sha256').update(content).digest('hex');
  const store = join(repository, '.git', 'lfs', 'objects', oid.slice(0, 2), oid.slice(2, 4));
  mkdirSync(store, { recursive: true });
  git('init', '--quiet', '--initial-branch=main');
  writeFileSync(join(store, oid), content);
  writeFileSync(
    join(repository, 'data.csv'),
    `version https://git-lfs.github.com/spec/v1\noid sha256:${oid}\nsize ${String(content.length)}\n`,
  );
  git('add', '--all');
  git('commit', '--quiet', '--no-verify', '-m', 'Add the data');
  writeFileSync(join(repository, 'data.csv'), content.replace('row 20\n', 'changed\n'));
  return repository;
}

test('compares the content of a Git LFS file and stages it only whole', async ({
  openBurl,
  workDirectory,
}) => {
  const page = await openBurl([makeLfsRepository(workDirectory)]);
  const list = page.getByRole('listbox', { name: 'Changed files' });

  await list.getByRole('option', { name: /data\.csv/ }).click();

  await expect(page.getByText('1 change', { exact: true })).toBeVisible();
  await expect(page.getByTestId('diff-new')).toContainText('changed');
  for (const name of ['Stage this change', 'Stage change 1']) {
    const button = page.getByRole('button', { name });
    await expect(button).toBeDisabled();
    await expect(button).toHaveAttribute('title', /can only be staged whole/);
  }
  await expect(list.getByRole('button', { name: 'Stage data.csv' })).toBeEnabled();
});

test('says that git does not know the lines of a Git LFS file', async ({ openBurl, workDirectory }) => {
  const page = await openBurl([makeLfsRepository(workDirectory)]);
  await page.getByRole('link', { name: 'Files' }).click();
  await page.getByRole('tree', { name: 'Files' }).getByRole('treeitem', { name: 'data.csv' }).click();

  await page.getByTestId('file-preview').getByText('row 10').click();
  await page.keyboard.press('Alt+h');
  await expect(page.getByRole('tab', { name: 'Line 10' })).toHaveAttribute('aria-selected', 'true');
  await expect(page.getByText('git has no history of its lines')).toBeVisible();

  await page.getByRole('tab', { name: 'Annotate' }).click();
  await expect(page.getByRole('region', { name: 'Annotate' })).toContainText('stored by Git LFS');
  await expect(page.getByTestId('annotate-gutter')).toBeHidden();
});
