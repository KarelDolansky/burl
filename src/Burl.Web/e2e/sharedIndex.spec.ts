import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

const headerLength = 12;

/**
 * Rewrites the change time, device and inode of the first entry of the index as git of the other system records them:
 * git on Windows leaves device and inode empty.
 */
function writeIndexAsTheOtherSystem(repository: string): void {
  const path = join(repository, '.git', 'index');
  const index = readFileSync(path);
  const isWindows = process.platform === 'win32';
  index.writeUInt32BE(1_600_000_000, headerLength);
  index.writeUInt32BE(isWindows ? 53 : 0, headerLength + 16);
  index.writeUInt32BE(isWindows ? 987_654 : 0, headerLength + 20);
  const format = execFileSync('git', ['-C', repository, 'rev-parse', '--show-object-format'], {
    encoding: 'utf8',
  }).trim();
  const end = index.length - createHash(format).digest().length;
  createHash(format).update(index.subarray(0, end)).digest().copy(index, end);
  writeFileSync(path, index);
}

test('offers the check that git on Windows and in WSL can share, and sets it', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const notice = page.getByRole('region', { name: 'Repository shared with another system' });
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await expect(notice).toBeHidden();

  writeIndexAsTheOtherSystem(fixtureRepository);
  await expect(notice).toBeVisible();
  await notice.getByRole('button', { name: 'Set it' }).click();

  await expect(notice).toBeHidden();
  const configured = execFileSync('git', ['config', '--local', '--get', 'core.checkStat'], {
    cwd: fixtureRepository,
    encoding: 'utf8',
  });
  expect(configured.trim()).toBe('minimal');
});

test('does not offer the shared check again once it was declined', async ({
  openBurl,
  fixtureRepository,
}) => {
  writeIndexAsTheOtherSystem(fixtureRepository);
  const page = await openBurl([fixtureRepository]);
  const notice = page.getByRole('region', { name: 'Repository shared with another system' });

  await notice.getByRole('button', { name: 'Not here' }).click();
  await expect(notice).toBeHidden();
  await page.reload();

  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await expect(notice).toBeHidden();
});
