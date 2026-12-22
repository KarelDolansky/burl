import { execFileSync } from 'node:child_process';
import { expect, test } from './burl';

function git(repository: string, ...args: string[]): string {
  return execFileSync('git', ['-C', repository, ...args], { encoding: 'utf8' }).trim();
}

test('stashes the changes, pops the stash and drops another', async ({ openBurl, fixtureRepository }) => {
  const changes = git(fixtureRepository, 'status', '--porcelain');
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+5');

  await page.getByRole('button', { name: 'Stash changes…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Stash the changes' });
  await dialog.getByRole('textbox', { name: 'Message (optional)' }).fill('Before the release');
  await dialog.getByRole('button', { name: 'Stash' }).click();

  const list = page.getByRole('listbox', { name: 'Stashes' });
  const stash = list.getByRole('option', { name: /Before the release/ });
  await expect(stash).toBeVisible();
  expect(git(fixtureRepository, 'status', '--porcelain')).toBe('');

  await stash.click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Pop' }).click();
  await expect(stash).toBeHidden();
  expect(git(fixtureRepository, 'status', '--porcelain')).toBe(changes);

  git(fixtureRepository, 'stash', 'push', '--quiet', '--message', 'Throwaway');
  const throwaway = list.getByRole('option', { name: /Throwaway/ });
  await throwaway.click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Drop…' }).click();
  await page
    .getByRole('alertdialog', { name: 'Drop stash@{0}?' })
    .getByRole('button', { name: 'Drop' })
    .click();

  await expect(throwaway).toBeHidden();
  expect(git(fixtureRepository, 'stash', 'list')).toBe('');
});
