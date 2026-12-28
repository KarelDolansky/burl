import { execFileSync } from 'node:child_process';
import { readFileSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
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

test('asks before a stash that would lose what a filter leaves out', async ({
  openBurl,
  fixtureRepository,
}) => {
  const notebook = join(fixtureRepository, 'analysis.nb');
  git(fixtureRepository, 'config', 'filter.strip.clean', 'sed /^output/d');
  writeFileSync(join(fixtureRepository, '.git/info/attributes'), '*.nb filter=strip\n');
  writeFileSync(notebook, 'code\noutput: 42\n');
  const page = await openBurl([fixtureRepository]);
  await page.getByRole('button', { name: 'Trust repository' }).click();
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+5');

  const stash = async () => {
    await page.getByRole('button', { name: 'Stash changes…' }).click();
    const dialog = page.getByRole('dialog', { name: 'Stash the changes' });
    await dialog.getByRole('textbox', { name: 'Message (optional)' }).fill('Analysis');
    await dialog.getByRole('button', { name: 'Stash' }).click();
  };
  const question = page.getByRole('alertdialog', { name: 'Some files would not come back whole' });
  await stash();
  await expect(question).toContainText('analysis.nb');
  await question.getByRole('button', { name: 'Cancel' }).click();
  await expect(question).toBeHidden();
  expect(git(fixtureRepository, 'stash', 'list')).toBe('');
  expect(readFileSync(notebook, 'utf8')).toBe('code\noutput: 42\n');

  await stash();
  await question.getByRole('button', { name: 'Stash anyway' }).click();
  await expect(
    page.getByRole('listbox', { name: 'Stashes' }).getByRole('option', { name: /Analysis/ }),
  ).toBeVisible();
  expect(git(fixtureRepository, 'show', 'stash@{0}^3:analysis.nb')).toBe('code');
});

test('adds changes that an interrupted merge left aside to the stashes', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  const notice = page.getByRole('region', { name: 'Changes put aside' });
  await expect(notice).toBeHidden();

  const left = git(fixtureRepository, 'stash', 'create');
  git(fixtureRepository, 'update-ref', 'MERGE_AUTOSTASH', left);
  await notice.getByRole('button', { name: 'Add to Stashes' }).click();

  await expect(notice).toBeHidden();
  expect(git(fixtureRepository, 'stash', 'list', '--format=%H')).toBe(left);
  await page.keyboard.press('Control+5');
  await expect(
    page.getByRole('listbox', { name: 'Stashes' }).getByRole('option', { name: /autostash/ }),
  ).toBeVisible();
});

test('adds a stash that git does not list any more to its list again', async ({
  openBurl,
  fixtureRepository,
}) => {
  git(fixtureRepository, 'stash', 'push', '--quiet', '--message', 'Before the power cut');
  const id = git(fixtureRepository, 'rev-parse', 'refs/stash');
  rmSync(join(fixtureRepository, '.git/logs/refs/stash'));
  expect(git(fixtureRepository, 'stash', 'list')).toBe('');
  writeFileSync(join(fixtureRepository, 'later.txt'), 'later\n');
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+5');

  const list = page.getByRole('listbox', { name: 'Stashes' });
  const missing = list.getByRole('option', { name: 'not listed On main: Before the power cut' });
  await missing.click({ button: 'right' });
  await expect(page.getByRole('menuitem')).toHaveText(['Add to the list']);
  await page.keyboard.press('Escape');
  const notice = page.getByRole('region', { name: 'Stashes that git does not list' });
  await notice.getByRole('button', { name: 'Add to the list' }).click();

  await expect(notice).toBeHidden();
  await expect(list.getByRole('option', { name: 'stash@{0} On main: Before the power cut' })).toBeVisible();
  expect(git(fixtureRepository, 'stash', 'list', '--format=%gd %H')).toBe(`stash@{0} ${id}`);
});
