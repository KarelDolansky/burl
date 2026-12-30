import { execFileSync } from 'node:child_process';
import { dirname, join } from 'node:path';
import { expect, test } from './burl';

function git(directory: string, ...args: string[]): string {
  return execFileSync(
    'git',
    [
      ...['-C', directory, '-c', 'safe.bareRepository=all'],
      ...['-c', 'user.name=Alice Example', '-c', 'user.email=alice@example.com', ...args],
    ],
    { encoding: 'utf8' },
  ).trim();
}

test('pushes the current branch, fetches new commits and pulls them', async ({
  openBurl,
  fixtureRepository,
}) => {
  const upstream = join(dirname(fixtureRepository), 'upstream.git');
  const other = join(dirname(fixtureRepository), 'other');
  execFileSync('git', ['init', '--quiet', '--bare', '--initial-branch', 'main', upstream]);
  git(fixtureRepository, 'remote', 'add', 'origin', upstream);
  git(fixtureRepository, 'push', '--quiet', '--set-upstream', 'origin', 'main');
  git(fixtureRepository, 'commit', '--quiet', '--allow-empty', '--message', 'Local work');

  const page = await openBurl([fixtureRepository]);
  await page.getByRole('button', { name: 'Push 1' }).click();
  const trust = page.getByRole('alertdialog', { name: 'Trust this repository to change it?' });
  await expect(trust).toContainText('remote.origin.url');
  await trust.getByRole('button', { name: 'Trust and continue' }).click();
  await expect
    .poll(() => git(upstream, 'rev-parse', 'main'))
    .toBe(git(fixtureRepository, 'rev-parse', 'HEAD'));
  await expect(page.getByRole('button', { name: 'Push', exact: true })).toBeVisible();

  execFileSync('git', ['clone', '--quiet', upstream, other]);
  git(other, 'commit', '--quiet', '--allow-empty', '--message', 'Work elsewhere');
  git(other, 'push', '--quiet', 'origin', 'main');

  await page.getByRole('button', { name: 'Fetch' }).click();
  await page.getByRole('button', { name: 'Pull 1' }).click();

  await expect.poll(() => git(fixtureRepository, 'log', '-1', '--format=%s')).toBe('Work elsewhere');
  await expect(page.getByRole('button', { name: 'Pull', exact: true })).toBeVisible();
});

test('forces only the branch that was rejected, not one checked out in a terminal meanwhile', async ({
  openBurl,
  fixtureRepository,
}) => {
  const upstream = join(dirname(fixtureRepository), 'upstream.git');
  const other = join(dirname(fixtureRepository), 'other');
  execFileSync('git', ['init', '--quiet', '--bare', '--initial-branch', 'main', upstream]);
  git(fixtureRepository, 'remote', 'add', 'origin', upstream);
  git(fixtureRepository, 'push', '--quiet', '--set-upstream', 'origin', 'main');
  git(fixtureRepository, 'push', '--quiet', 'origin', 'main:second');
  git(fixtureRepository, 'fetch', '--quiet');
  git(fixtureRepository, 'commit', '--quiet', '--allow-empty', '--message', 'Local work');
  execFileSync('git', ['clone', '--quiet', upstream, other]);
  git(other, 'commit', '--quiet', '--allow-empty', '--message', 'Work elsewhere');
  git(other, 'push', '--quiet', 'origin', 'main');
  git(fixtureRepository, 'fetch', '--quiet');
  const before = git(upstream, 'rev-parse', 'main', 'second');

  const page = await openBurl([fixtureRepository]);
  await page.getByRole('button', { name: 'Push 1' }).click();
  await page.getByRole('button', { name: 'Trust and continue' }).click();
  const rejected = page.getByRole('alertdialog', { name: 'Push rejected' });
  await expect(rejected.getByRole('listitem')).toContainText(['Work elsewhere']);
  git(fixtureRepository, 'switch', '--quiet', '--create', 'second');
  git(fixtureRepository, 'branch', '--quiet', '--set-upstream-to', 'origin/second');
  await expect(page.getByRole('button', { name: 'second', includeHidden: true })).toHaveCount(1);
  await rejected.getByRole('button', { name: 'Force push' }).click();

  await expect(page.getByRole('alert').filter({ hasText: "meant for the branch 'main'" })).toBeVisible();
  expect(git(upstream, 'rev-parse', 'main', 'second')).toBe(before);
});

test('shows what the push of a new branch sends before it does', async ({
  openBurl,
  fixtureRepository,
}, testInfo) => {
  const upstream = testInfo.outputPath('upstream.git');
  git(fixtureRepository, 'init', '--quiet', '--bare', upstream);
  git(fixtureRepository, 'remote', 'add', 'origin', upstream);
  git(fixtureRepository, 'push', '--quiet', 'origin', 'HEAD~2:refs/heads/main');
  git(fixtureRepository, 'switch', '--quiet', '--create', 'feat/x');
  const sent = git(fixtureRepository, 'log', '--format=%s', 'feat/x', '^origin/main').split('\n');
  const page = await openBurl([fixtureRepository]);

  await page.getByRole('button', { name: 'Push' }).click();
  await page.getByRole('button', { name: 'Trust and continue' }).click();

  const dialog = page.getByRole('alertdialog', { name: 'Push feat/x' });
  await expect(dialog).toContainText('feat/x on origin');
  await expect(dialog).toContainText(upstream);
  await expect(dialog).toContainText('The push creates it.');
  const commits = dialog.getByRole('list', { name: 'Commits to push' }).getByRole('listitem');
  await expect(commits).toHaveCount(sent.length);
  for (const [i, subject] of sent.entries()) {
    await expect(commits.nth(i)).toContainText(subject);
  }
  expect(git(upstream, 'branch', '--list', 'feat/x')).toBe('');

  await dialog.getByRole('button', { name: 'Push' }).click();

  await expect(dialog).toHaveCount(0);
  await expect.poll(() => git(upstream, 'branch', '--list', 'feat/x')).toContain('feat/x');
  expect(git(upstream, 'rev-parse', 'feat/x')).toBe(git(fixtureRepository, 'rev-parse', 'HEAD'));
  await expect
    .poll(() => git(fixtureRepository, 'rev-parse', '--abbrev-ref', 'feat/x@{upstream}'))
    .toBe('origin/feat/x');
});
