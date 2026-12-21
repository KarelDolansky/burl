import { execFileSync } from 'node:child_process';
import { chmodSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

function status(repository: string): string[] {
  return execFileSync('git', ['-C', repository, 'status', '--porcelain', '--untracked-files=all'], {
    encoding: 'utf8',
  })
    .split('\n')
    .filter((line) => line !== '');
}

test('stages and unstages files from the keyboard, the row buttons and the group labels', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list.getByText(/^Unstaged\s*2/)).toBeVisible();

  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Space');

  await expect(list.getByText(/^Staged\s*3/)).toBeVisible();
  await expect(list.getByText(/^Unstaged\s*1/)).toBeVisible();
  expect(status(fixtureRepository)).toContain('M  README.md');

  await list.getByRole('option', { name: /README\.md/ }).hover();
  await list.getByRole('button', { name: 'Unstage README.md' }).click();
  await expect(list.getByText(/^Unstaged\s*2/)).toBeVisible();
  expect(status(fixtureRepository)).toContain(' M README.md');

  await list.getByRole('button', { name: 'Stage all untracked' }).click();
  await expect(list.getByText(/^Untracked/)).toBeHidden();
  expect(status(fixtureRepository)).toEqual(
    expect.arrayContaining(['A  scratch/more/idea.txt', 'A  scratch/todo.txt']),
  );

  await list.getByRole('button', { name: 'Unstage all' }).click();
  await expect(list.getByText(/^Staged/)).toBeHidden();
  expect(status(fixtureRepository).filter((line) => !line.startsWith(' ') && !line.startsWith('?'))).toEqual(
    [],
  );
});

test('discards the changes of a file after confirming and undoes the discard', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  const readme = join(fixtureRepository, 'README.md');
  const edited = readFileSync(readme, 'utf8');

  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Delete');
  const dialog = page.getByRole('alertdialog', { name: 'Discard changes?' });
  await expect(dialog).toContainText('README.md');
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Discard' }).click();

  const undo = page.getByRole('status').filter({ hasText: 'Discarded the changes of 1 file.' });
  await expect(undo).toBeVisible();
  await expect(list.getByRole('option', { name: /README\.md/ })).toBeHidden();
  expect(readFileSync(readme, 'utf8')).not.toBe(edited);

  await undo.getByRole('button', { name: 'Undo' }).click();
  await expect(list.getByRole('option', { name: /README\.md/ })).toBeVisible();
  await expect(undo).toBeHidden();
  expect(readFileSync(readme, 'utf8')).toBe(edited);
});

test('asks to trust a repository with a hook before changing it', async ({ openBurl, fixtureRepository }) => {
  const hooks = join(fixtureRepository, '.git', 'hooks');
  mkdirSync(hooks, { recursive: true });
  const hook = join(hooks, 'pre-commit');
  writeFileSync(hook, '#!/bin/sh\nexit 0\n');
  chmodSync(hook, 0o755);
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });

  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Space');

  const dialog = page.getByRole('alertdialog', { name: 'Trust this repository to change it?' });
  await expect(dialog).toContainText('hooks/pre-commit');
  expect(status(fixtureRepository)).toContain(' M README.md');

  await dialog.getByRole('button', { name: 'Trust and continue' }).click();
  await expect(dialog).toBeHidden();
  await expect(list.getByText(/^Staged\s*3/)).toBeVisible();
  expect(status(fixtureRepository)).toContain('M  README.md');
});
