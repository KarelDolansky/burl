import { execFileSync } from 'node:child_process';
import { join } from 'node:path';
import { expect, test } from './burl';

function git(repository: string, ...args: string[]): string {
  return execFileSync('git', ['-C', repository, ...args], {
    encoding: 'utf8',
    env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1', LC_ALL: 'C' },
  });
}

function lines(output: string): string[] {
  return output.split('\n').filter((line) => line !== '');
}

function baseNames(paths: string[]): string[] {
  return paths.map((path) => path.split('/').pop() ?? path);
}

test('compares a branch from its merge base with its files and commits', async ({
  openBurl,
  fixtureRepository,
}) => {
  const threeDotFiles = lines(git(fixtureRepository, 'diff', '--name-only', 'main...topic/unmerged'));
  const threeDotCommits = lines(git(fixtureRepository, 'log', '--format=%s', 'main..topic/unmerged'));
  const twoDotFiles = lines(git(fixtureRepository, 'diff', '--name-only', 'main', 'topic/unmerged'));
  const mergeBase = git(fixtureRepository, 'merge-base', 'main', 'topic/unmerged').trim();
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.keyboard.press('Control+6');
  await page.getByRole('button', { name: 'First revision' }).click();
  const from = page.getByRole('dialog', { name: 'Compare from a branch or revision' });
  await from.getByRole('group', { name: 'Branches' }).getByRole('option', { name: /^main/ }).click();
  await page.getByRole('button', { name: 'Second revision' }).click();
  const to = page.getByRole('dialog', { name: 'Compare with a branch or revision' });
  await to
    .getByRole('group', { name: 'Branches' })
    .getByRole('option', { name: /^topic\/unmerged/ })
    .click();

  await expect(page).toHaveURL(/compare\?a=main&b=topic%2Funmerged&mode=three-dot/);
  await expect(page.getByText(`Merge base ${mergeBase.slice(0, 7)}`)).toBeVisible();
  const files = page.getByRole('listbox', { name: 'Files of the comparison' });
  await expect(files.getByRole('option')).toHaveCount(threeDotFiles.length);
  for (const name of baseNames(threeDotFiles)) {
    await expect(files.getByRole('option', { name: new RegExp(name) })).toBeVisible();
  }

  await files.getByRole('option').first().dblclick();
  const diff = page.getByRole('region', { name: 'Diff of the commit file' });
  await expect(diff).toContainText(threeDotFiles[0] ?? '');
  await expect(diff.getByText('attempts').first()).toBeVisible();

  await page.getByRole('tab', { name: 'Commits' }).click();
  const commits = page.getByRole('listbox', { name: 'Commits' });
  await expect(commits.getByRole('option')).toHaveCount(threeDotCommits.length);
  await commits.getByRole('option').first().click();
  await expect(page.getByRole('region', { name: 'Commit detail' }).getByRole('heading')).toHaveText(
    threeDotCommits[0] ?? '',
  );

  await page.getByRole('tab', { name: /^Files/ }).click();
  await page.getByRole('button', { name: '..', exact: true }).click();
  await expect(page).toHaveURL(/mode=two-dot/);
  await expect(files.getByRole('option')).toHaveCount(twoDotFiles.length);
});

test('shows a stash with its changes and untracked files', async ({ openBurl, fixtureRepository }) => {
  git(fixtureRepository, 'stash', 'push', '--quiet', '--include-untracked', '--message', 'Work in progress');
  const changed = lines(git(fixtureRepository, 'diff', '--name-only', 'stash@{0}^1', 'stash@{0}'));
  const untracked = lines(git(fixtureRepository, 'ls-tree', '-r', '--name-only', 'stash@{0}^3'));
  expect(untracked.length).toBeGreaterThan(0);
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('navigation', { name: 'Views' })).toBeVisible();

  await page.keyboard.press('Control+5');
  await page
    .getByRole('listbox', { name: 'Stashes' })
    .getByRole('option', { name: /Work in progress/ })
    .click();

  const detail = page.getByRole('region', { name: 'Stash detail' });
  await expect(detail.getByRole('heading')).toHaveText('On main: Work in progress');
  const changes = detail.getByRole('listbox', { name: 'Stashed changes' });
  const untrackedFiles = detail.getByRole('listbox', { name: 'Stashed untracked files' });
  await expect(changes.getByRole('option')).toHaveCount(changed.length);
  await expect(untrackedFiles.getByRole('option')).toHaveCount(untracked.length);
  for (const name of baseNames(untracked)) {
    await expect(untrackedFiles.getByRole('option', { name: new RegExp(name) })).toBeVisible();
  }

  await untrackedFiles.getByRole('option', { name: /todo\.txt/ }).dblclick();
  const diff = page.getByRole('region', { name: 'Diff of the commit file' });
  await expect(diff).toContainText('scratch/todo.txt');
  await expect(diff.getByText('Untracked note.')).toBeVisible();
  await diff.getByRole('button', { name: 'Back to the stashes' }).click();
  await expect(page.getByRole('listbox', { name: 'Stashes' })).toBeVisible();
});

test('lists branches with their last commit and opens a worktree in a new tab', async ({
  openBurl,
  fixtureRepository,
  workDirectory,
}) => {
  const linked = join(workDirectory, 'linked');
  git(fixtureRepository, 'worktree', 'add', '--quiet', '-b', 'linked-work', linked, 'topic/unmerged');
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.keyboard.press('Control+4');
  const list = page.getByRole('listbox', { name: 'Branches, tags, worktrees and submodules' });
  const topic = list.getByRole('option', { name: 'topic/unmerged', exact: true });
  await expect(topic).toContainText('Document attempts');
  await expect(list.getByRole('option', { name: 'v1.0.0', exact: true })).toBeVisible();
  const worktree = list.getByRole('option', { name: /linked$/ });
  await expect(worktree).toContainText('linked-work');

  await topic.click();
  await expect(page).toHaveURL(/\/history\?ref=refs%2Fheads%2Ftopic%2Funmerged/);
  await expect(page.getByRole('listbox', { name: 'Commits' }).getByRole('option').first()).toContainText(
    'Document attempts',
  );

  await page.keyboard.press('Control+4');
  await worktree.getByRole('button', { name: 'Open' }).click();
  const tabs = page.getByRole('navigation', { name: 'Repositories' });
  await expect(tabs.locator('[aria-current="page"]')).toHaveText('linked');
});
