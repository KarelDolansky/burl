import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { expect, test } from './burl';

test('clones a repository from the start page and opens the clone', async ({
  openBurl,
  fixtureRepository,
}) => {
  const parent = join(dirname(fixtureRepository), 'clones');
  mkdirSync(parent);
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.getByRole('link', { name: 'Open a repository' }).click();

  await page.getByRole('button', { name: 'Clone…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Clone a repository' });
  await dialog.getByLabel('Repository').fill(fixtureRepository);
  await dialog.getByLabel('Create it in').fill(parent);
  await expect(dialog.getByLabel('Name')).toHaveValue('fixture');
  await dialog.getByLabel('Name').fill('copy');
  await dialog.getByRole('button', { name: 'Clone', exact: true }).click();

  await expect(dialog).toBeHidden();
  await expect(
    page.getByRole('navigation', { name: 'Repositories' }).getByRole('link', { name: 'copy', exact: true }),
  ).toHaveAttribute('aria-current', 'page');
  expect(execFileSync('git', ['-C', join(parent, 'copy'), 'remote'], { encoding: 'utf8' }).trim()).toBe(
    'origin',
  );
});

test('a clone into a folder with files is refused and the dialog stays', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.getByRole('link', { name: 'Open a repository' }).click();
  await page.getByRole('button', { name: 'Clone…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Clone a repository' });
  await dialog.getByLabel('Repository').fill(fixtureRepository);
  await dialog.getByLabel('Create it in').fill(dirname(fixtureRepository));
  await dialog.getByRole('button', { name: 'Clone', exact: true }).click();

  await expect(dialog.getByRole('alert')).toContainText('is not empty');
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(dialog).toBeHidden();
});

test('creates a repository in a folder with files, from the command palette', async ({
  openBurl,
  fixtureRepository,
}) => {
  const folder = join(dirname(fixtureRepository), 'notes');
  mkdirSync(folder);
  writeFileSync(join(folder, 'first.txt'), 'first\n');
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.keyboard.press('Control+K');
  const palette = page.getByRole('dialog', { name: 'Commands' });
  await palette.getByRole('combobox').fill('create a repository');
  await palette.getByRole('combobox').press('Enter');
  const dialog = page.getByRole('dialog', { name: 'Create a repository' });
  await dialog.getByLabel('Folder').fill(folder);
  await dialog.getByRole('button', { name: 'Create', exact: true }).click();

  await expect(
    page.getByRole('listbox', { name: 'Changed files' }).getByRole('option', { name: /first\.txt/ }),
  ).toBeVisible();
  expect(existsSync(join(folder, '.git'))).toBe(true);
});
