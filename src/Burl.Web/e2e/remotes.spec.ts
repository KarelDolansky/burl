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
