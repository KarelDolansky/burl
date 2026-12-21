import { execFileSync } from 'node:child_process';
import { expect, test } from './burl';

function trackedFiles(repository: string): string[] {
  return execFileSync('git', ['-C', repository, 'ls-files', '-z'], { encoding: 'utf8' })
    .split('\0')
    .filter((path) => path !== '');
}

test('goes to a tracked file from any view with Ctrl+P', async ({ openBurl, fixtureRepository }) => {
  const tracked = trackedFiles(fixtureRepository);
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.keyboard.press('Control+P');
  const dialog = page.getByRole('dialog', { name: 'Go to file' });
  const files = dialog.getByRole('listbox', { name: 'Files' });
  await expect(files).toHaveAttribute('aria-busy', 'false');
  await expect(files.getByRole('option')).toHaveCount(tracked.length);

  await dialog.getByRole('combobox').fill('hlpts');
  await expect(files.getByRole('option').first()).toHaveAttribute('title', 'src/helpers.ts');
  await dialog.getByRole('combobox').press('Enter');

  await expect(dialog).toBeHidden();
  await expect(page).toHaveURL(/\/files\?path=src%2Fhelpers\.ts$/);
  await expect(page.getByTestId('file-preview')).toContainText('export const maxDelay = 10_000;');
  await expect(
    page.getByRole('tree', { name: 'Files' }).getByRole('treeitem', { selected: true }),
  ).toHaveText(/helpers\.ts/);
});
