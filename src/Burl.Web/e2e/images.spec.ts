import { execFileSync } from 'node:child_process';
import { mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

/** A picture of one transparent pixel. */
const picture = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==',
  'base64',
);

const signatureLength = 8;

function makePictures(workDirectory: string): string {
  const repository = join(workDirectory, 'pictures');
  mkdirSync(repository);
  const git = (...args: string[]) => {
    execFileSync(
      'git',
      [
        '-c',
        'user.name=Alice Example',
        '-c',
        'user.email=alice@example.com',
        '-c',
        'core.safecrlf=false',
        ...args,
      ],
      { cwd: repository },
    );
  };
  for (const name of ['large.png', 'damaged.png', 'target.png']) {
    writeFileSync(join(repository, name), picture);
  }
  git('init', '--quiet', '--initial-branch=main');
  git('add', '--all');
  git('commit', '--quiet', '--no-verify', '-m', 'Add the pictures');
  writeFileSync(join(repository, 'large.png'), Buffer.concat([picture, Buffer.alloc(6 * 1024 * 1024)]));
  writeFileSync(join(repository, 'damaged.png'), picture.subarray(0, signatureLength + 4));
  rmSync(join(repository, 'target.png'));
  writeFileSync(join(repository, 'target.png'), '../shared/target.png');
  return repository;
}

test('compares images, also a large one, a damaged one and one that became text', async ({
  openBurl,
  workDirectory,
}) => {
  const page = await openBurl([makePictures(workDirectory)]);
  const list = page.getByRole('listbox', { name: 'Changed files' });

  await list.getByRole('option', { name: /large\.png/ }).click();
  await expect(page.getByRole('img', { name: 'Index' })).toBeVisible();
  await expect(page.getByText('No text changes')).toBeVisible();
  await page.getByRole('button', { name: 'Load anyway' }).click();
  await expect(page.getByRole('img', { name: 'Working tree' })).toBeVisible();

  await list.getByRole('option', { name: /damaged\.png/ }).click();
  await expect(page.getByRole('img', { name: 'Index' })).toBeVisible();
  await expect(page.getByText('The image is damaged and cannot be shown.')).toBeVisible();

  await list.getByRole('option', { name: /target\.png/ }).click();
  await expect(page.getByRole('img', { name: 'Index' })).toBeVisible();
  await expect(page.getByText('../shared/target.png')).toBeVisible();
});
