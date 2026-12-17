import { execFileSync } from 'node:child_process';
import { readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { expect, test } from './burl';

test('edits the working-tree side, follows the edit with hunks and saves it with Ctrl+S', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list
    .getByRole('option', { name: /app\.ts/ })
    .last()
    .click();
  const editor = page.getByTestId('diff-new');
  await expect(editor).toHaveAttribute('data-editable', 'true');
  await expect(page.getByTestId('diff-old')).toHaveClass(/burl-readonly/);
  await expect(page.getByText('Editable', { exact: true })).toBeVisible();
  await expect(page.getByRole('img', { name: '1 change' })).toBeVisible();

  await editor.locator('.view-lines').click();
  await page.keyboard.press('Control+Home');
  await page.keyboard.type('// edited in Burl\n');

  await expect(page.getByRole('img', { name: '2 changes' })).toBeVisible();
  await expect(page.getByLabel('Unsaved changes').first()).toBeVisible();
  await expect(list.getByRole('option', { selected: true })).toContainText('●');
  const file = path.join(fixtureRepository, 'src', 'app.ts');
  expect(await readFile(file, 'utf8')).not.toContain('edited in Burl');

  await page.keyboard.press('Control+s');

  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);
  await expect.poll(() => readFile(file, 'utf8')).toMatch(/^\/\/ edited in Burl\nimport/);
  await expect(page.getByRole('img', { name: '2 changes' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('follows the file on disk after an edit that only joined its mixed line breaks', async ({
  openBurl,
  fixtureRepository,
}) => {
  const file = path.join(fixtureRepository, 'mixed.cs');
  await writeFile(file, 'class A\r\n{\r\n    int a;\n}\r\n');
  execFileSync('git', ['-C', fixtureRepository, 'add', 'mixed.cs']);
  await writeFile(file, 'class A\r\n{\r\n    int a;\n    int b;\r\n}\r\n');
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /mixed\.cs/ })
    .last()
    .click();
  const editor = page.getByTestId('diff-new');
  await expect(editor).toHaveAttribute('data-editable', 'true');
  await editor.locator('.view-lines').click();
  await page.keyboard.type('x');
  await page.keyboard.press('Backspace');
  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);

  await writeFile(file, 'class A\r\n{\r\n    int a;\n    int changed;\r\n}\r\n');

  await expect(editor).toContainText('int changed;');
  await expect(page.getByRole('alert').filter({ hasText: 'changed on disk' })).toHaveCount(0);
});

test('keeps unsaved edits when the file changes on disk and reloads on request', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /README\.md/ })
    .click();
  const editor = page.getByTestId('diff-new');
  await editor.locator('.view-lines').click();
  await page.keyboard.press('Control+End');
  await page.keyboard.type('Mine.');
  await expect(page.getByLabel('Unsaved changes').first()).toBeVisible();

  await writeFile(path.join(fixtureRepository, 'README.md'), '# Changed elsewhere\n');

  const notice = page.getByRole('alert').filter({ hasText: 'changed on disk' });
  await expect(notice).toBeVisible();
  await expect(editor).toContainText('Mine.');

  await notice.getByRole('button', { name: 'Reload from disk' }).click();
  await expect(editor).toContainText('# Changed elsewhere');
  await expect(editor).not.toContainText('Mine.');
  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);
});

test('asks before closing a repository with unsaved changes', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /README\.md/ })
    .click();
  await page.getByTestId('diff-new').locator('.view-lines').click();
  await page.keyboard.press('Control+Home');
  await page.keyboard.type('x');
  await expect(
    page.getByRole('navigation', { name: 'Repositories' }).getByLabel('Unsaved changes'),
  ).toBeVisible();

  await page.getByRole('button', { name: 'Close fixture' }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Close fixture: save your changes?' });
  await expect(dialog).toContainText('README.md');
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(dialog).toHaveCount(0);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.getByRole('button', { name: 'Close fixture' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Save' }).click();

  await expect(page.getByRole('heading', { name: 'Open a repository' })).toBeVisible();
  await expect
    .poll(() => readFile(path.join(fixtureRepository, 'README.md'), 'utf8'))
    .toMatch(/^x# Retry queue/);
});

test('reverts a change with its arrow and undoes the revert with Ctrl+Z', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /app\.ts/ })
    .last()
    .click();
  const editor = page.getByTestId('diff-new');
  await expect(editor).toContainText('export const draft = true;');

  await page.getByRole('button', { name: 'Revert change 1' }).click();

  await expect(editor).not.toContainText('export const draft = true;');
  await expect(page.getByRole('img', { name: '0 changes' })).toBeVisible();
  await expect(page.getByLabel('Unsaved changes').first()).toBeVisible();

  await page.keyboard.press('Control+z');

  await expect(editor).toContainText('export const draft = true;');
  await expect(page.getByRole('img', { name: '1 change' })).toBeVisible();
  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);

  await page.getByRole('button', { name: 'Revert change 1' }).click();
  await page.keyboard.press('Control+s');

  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);
  const staged = execFileSync('git', ['show', ':src/app.ts'], { cwd: fixtureRepository });
  await expect.poll(() => readFile(path.join(fixtureRepository, 'src', 'app.ts'))).toEqual(staged);
});

test('merges an edit with a newer version on disk per change and saves the result', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /README\.md/ })
    .click();
  await page.getByTestId('diff-new').locator('.view-lines').click();
  await page.keyboard.press('Control+End');
  await page.keyboard.type('Mine.');
  const file = path.join(fixtureRepository, 'README.md');
  const onDisk = await readFile(file, 'utf8');
  await writeFile(file, onDisk.replace('# Retry queue', '# Retry queue v2'));

  await page
    .getByRole('alert')
    .filter({ hasText: 'changed on disk' })
    .getByRole('button', { name: 'Merge…' })
    .click();

  const merge = page.getByRole('region', { name: 'Merge README.md' });
  await expect(merge.getByTestId('merge-disk')).toContainText('# Retry queue v2');
  await expect(merge.getByTestId('merge-mine')).toContainText('Mine.');
  await expect(merge.getByTestId('merge-ribbons-disk')).toHaveAccessibleName('2 changes');
  await merge.getByRole('button', { name: 'Take change 1 from disk' }).click();
  await expect(merge.getByTestId('merge-result')).toContainText('# Retry queue v2');
  await expect(merge.getByTestId('merge-ribbons-disk')).toHaveAccessibleName('1 change');

  await page.keyboard.press('Control+s');

  await expect(merge).toHaveCount(0);
  await expect
    .poll(() => readFile(file, 'utf8'))
    .toBe(`${onDisk.replace('# Retry queue', '# Retry queue v2')}Mine.`);
  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);
  await expect(page.getByRole('alert').filter({ hasText: 'changed on disk' })).toHaveCount(0);
});

test('lets the browser ask before a tab with unsaved changes closes', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /README\.md/ })
    .click();
  await page.getByTestId('diff-new').locator('.view-lines').click();
  await page.keyboard.type('x');
  await expect(page.getByLabel('Unsaved changes').first()).toBeVisible();

  const dialog = page.waitForEvent('dialog');
  await page.close({ runBeforeUnload: true });

  const prompt = await dialog;
  expect(prompt.type()).toBe('beforeunload');
  await prompt.dismiss();
  expect(page.isClosed()).toBe(false);
});
