import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

const lines = ['one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine', 'ten'];

/** A repository where line 3 is added, then changed in a rename, then changed again; returns it and the commit ids. */
function makeRenameHistory(workDirectory: string): { repository: string; ids: string[] } {
  const repository = join(workDirectory, 'annotate');
  mkdirSync(repository);
  const identity = {
    GIT_CONFIG_NOSYSTEM: '1',
    GIT_AUTHOR_NAME: 'Alice Example',
    GIT_AUTHOR_EMAIL: 'alice@example.com',
    GIT_COMMITTER_NAME: 'Alice Example',
    GIT_COMMITTER_EMAIL: 'alice@example.com',
  };
  const git = (args: string[], date = '2026-01-01T00:00:00+00:00') =>
    execFileSync('git', args, {
      cwd: repository,
      encoding: 'utf8',
      env: { ...process.env, ...identity, GIT_AUTHOR_DATE: date, GIT_COMMITTER_DATE: date },
    }).trim();
  const commit = (message: string, date: string) => {
    git(['add', '--all']);
    git(['commit', '--quiet', '--no-verify', '-m', message], date);
    return git(['rev-parse', 'HEAD']);
  };
  const write = (path: string, third: string) => {
    writeFileSync(join(repository, path), [...lines.slice(0, 2), third, ...lines.slice(3)].join('\n') + '\n');
  };

  git(['init', '--quiet', '--initial-branch=main']);
  write('first.txt', 'three');
  const added = commit('Add the file', '2026-01-01T10:00:00+00:00');
  git(['mv', 'first.txt', 'second.txt']);
  write('second.txt', 'THREE');
  const renamed = commit('Rename and shout', '2026-01-02T10:00:00+00:00');
  write('second.txt', 'Three!');
  const changed = commit('Calm down', '2026-01-03T10:00:00+00:00');
  return { repository, ids: [changed, renamed, added] };
}

test('annotate previous revision walks a line back across a rename to the commit that added it', async ({
  openBurl,
  workDirectory,
}) => {
  const { repository, ids } = makeRenameHistory(workDirectory);
  const page = await openBurl([repository]);
  await page.getByRole('link', { name: 'Files' }).click();
  await page.getByRole('tree', { name: 'Files' }).getByRole('treeitem', { name: 'second.txt' }).click();
  await page.getByRole('tab', { name: 'Annotate' }).click();

  const gutter = page.getByTestId('annotate-gutter');
  const third = gutter.locator('[data-line="3"]');
  const annotatePrevious = async () => {
    await third.click({ button: 'right' });
    await page.getByRole('menuitem', { name: 'Annotate previous revision' }).click();
  };

  await expect(third).toHaveAttribute('aria-label', 'Line 3: Calm down');
  await expect(gutter.locator('[data-line="1"]')).toHaveAttribute('aria-label', 'Line 1: Add the file');

  await annotatePrevious();
  await expect(page.getByRole('region', { name: 'Annotate' })).toContainText(ids[1]?.slice(0, 7) ?? '');
  await expect(third).toHaveAttribute('aria-label', 'Line 3: Rename and shout');
  await expect(page.getByTestId('annotate-text')).toContainText('THREE');

  await annotatePrevious();
  await expect(third).toHaveAttribute('aria-label', 'Line 3: Add the file');
  await expect(
    page.getByRole('tree', { name: 'Files' }).getByRole('treeitem', { selected: true }),
  ).toHaveText(/first\.txt/);
  await third.click({ button: 'right' });
  await expect(page.getByRole('menuitem', { name: 'Annotate previous revision' })).toBeDisabled();
  await page.keyboard.press('Escape');

  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await expect(third).toHaveAttribute('aria-label', 'Line 3: Rename and shout');
  await page.keyboard.press('Alt+ArrowLeft');
  await expect(third).toHaveAttribute('aria-label', 'Line 3: Calm down');
  await page.keyboard.press('Alt+ArrowRight');
  await expect(third).toHaveAttribute('aria-label', 'Line 3: Rename and shout');
  await page.getByRole('button', { name: 'Forward', exact: true }).click();
  await expect(third).toHaveAttribute('aria-label', 'Line 3: Add the file');
});

test('annotate gutter columns can be chosen and a click opens the commit', async ({
  openBurl,
  workDirectory,
}) => {
  const { repository, ids } = makeRenameHistory(workDirectory);
  const page = await openBurl([repository]);
  await page.getByRole('link', { name: 'Files' }).click();
  await page.getByRole('tree', { name: 'Files' }).getByRole('treeitem', { name: 'second.txt' }).click();
  await page.getByRole('tab', { name: 'Annotate' }).click();

  const first = page.getByTestId('annotate-gutter').locator('[data-line="1"]');
  await expect(first).toContainText('Alice Example');
  await expect(first).toContainText('2026-01-01');
  await page.getByRole('button', { name: 'Commit', exact: true }).click();
  await page.getByRole('button', { name: 'Author', exact: true }).click();
  await expect(first).toContainText(ids[2]?.slice(0, 7) ?? '');
  await expect(first).not.toContainText('Alice Example');

  await page.getByTestId('annotate-gutter').locator('[data-line="3"]').click();
  await expect(page.getByRole('region', { name: 'Commit detail' }).getByRole('heading')).toHaveText(
    'Calm down',
  );
});

function gitLogL(repository: string, range: string, path: string): string[] {
  return execFileSync('git', ['log', '-s', '--format=%s', `-L${range}:${path}`, 'HEAD'], {
    cwd: repository,
    encoding: 'utf8',
    env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1' },
  })
    .split('\n')
    .filter((line) => line !== '');
}

test('history for selection lists the commits git log -L lists and the diff of the range', async ({
  openBurl,
  workDirectory,
}) => {
  const { repository } = makeRenameHistory(workDirectory);
  const page = await openBurl([repository]);
  await page.getByRole('link', { name: 'Files' }).click();
  await page.getByRole('tree', { name: 'Files' }).getByRole('treeitem', { name: 'second.txt' }).click();

  const preview = page.getByTestId('file-preview');
  await preview.getByText('Three!').click();
  await page.keyboard.press('Alt+h');

  await expect(page.getByRole('tab', { name: 'Line 3' })).toHaveAttribute('aria-selected', 'true');
  const commits = page.getByRole('listbox', { name: 'Commits' });
  const subjects = gitLogL(repository, '3,3', 'second.txt');
  expect(subjects).toEqual(['Calm down', 'Rename and shout', 'Add the file']);
  await expect(commits.getByRole('option')).toHaveCount(subjects.length);
  await expect(commits.getByRole('option')).toContainText(subjects);
  await commits.getByRole('option', { name: /Rename and shout/ }).click();
  const diff = page.getByTestId('line-diff');
  await expect(diff).toContainText('-three');
  await expect(diff).toContainText('+THREE');

  await page.getByRole('tab', { name: 'Annotate' }).click();
  const text = page.getByTestId('annotate-text');
  await text.getByText('one', { exact: true }).click();
  await page.keyboard.press('Shift+ArrowDown');
  await page.keyboard.press('Shift+ArrowDown');
  await page.keyboard.press('Alt+h');

  await expect(page.getByRole('tab', { name: 'Lines 1–3' })).toHaveAttribute('aria-selected', 'true');
  await expect(commits.getByRole('option')).toHaveCount(gitLogL(repository, '1,3', 'second.txt').length);
});
