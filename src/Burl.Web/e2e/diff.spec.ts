import { execFileSync } from 'node:child_process';
import { writeFile } from 'node:fs/promises';
import path from 'node:path';
import { expect, preferencesSaved, test } from './burl';

test('shows the selected change side by side with a ribbon per change', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });

  await list
    .getByRole('option', { name: /app\.ts/ })
    .first()
    .click();

  await expect(page.getByTestId('side-by-side-diff')).toBeVisible();
  await expect(page.getByTestId('diff-new')).toContainText('export const version = 1;');
  await expect(page.getByTestId('diff-old')).not.toContainText('export const version = 1;');
  await expect(page.getByRole('img', { name: '1 change' })).toBeVisible();
  await expect(page.getByTestId('diff-ribbons').locator('[data-kind="added"]')).toHaveCount(1);
});

test('moves through the changes with F7 and continues in the next file', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list
    .getByRole('option', { name: /app\.ts/ })
    .first()
    .click();
  await expect(page.getByTestId('side-by-side-diff')).toBeVisible();

  await page.keyboard.press('F7');
  await expect(page.getByText('Change 1 of 1')).toBeVisible();

  await page.keyboard.press('F7');
  await expect(page.getByRole('status')).toHaveText('Last change. Press F7 again for the next file.');

  await page.keyboard.press('F7');
  await expect(list.getByRole('option', { selected: true })).toContainText('new.ts');
  await expect(page.getByTestId('diff-new')).toContainText('export const created = true;');
  await expect(page.getByText('Change 1 of 1')).toBeVisible();

  await page.keyboard.press('Shift+F7');
  await expect(page.getByRole('status')).toHaveText(
    'First change. Press Shift+F7 again for the previous file.',
  );
  await page.keyboard.press('Shift+F7');
  await expect(list.getByRole('option', { selected: true })).toContainText('app.ts');
});

test('moves through the changes with F7 while the cursor is on a word that occurs again', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /app\.ts/ })
    .first()
    .click();
  const editor = page.getByTestId('diff-new');
  await editor.getByText('attempt').first().click();
  await expect(editor.locator('.wordHighlightText').first()).toBeVisible();

  await page.keyboard.press('F7');
  await expect(page.getByText('Change 1 of 1')).toBeVisible();
});

test('switches to the unified layout and keeps it after a reload', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /app\.ts/ })
    .first()
    .click();
  await expect(page.getByTestId('side-by-side-diff')).toBeVisible();

  const saved = preferencesSaved(page, 'diffLayout', 'Unified');
  await page.getByRole('radiogroup', { name: 'Layout' }).getByRole('radio', { name: 'Unified' }).click();
  await saved;

  const unified = page.getByTestId('unified-diff');
  await expect(unified).toContainText('export const version = 1;');
  await expect(unified).toContainText('await delay(2 ** attempt * 100);');

  await page.reload();
  await expect(page.getByTestId('unified-diff')).toBeVisible();
  await expect(page.getByRole('radio', { name: 'Unified' })).toHaveAttribute('aria-checked', 'true');
});

test('expands an untracked directory and shows its file as added', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });

  await list.getByRole('option', { name: /scratch/ }).click();
  await list.getByRole('option', { name: /todo\.txt/ }).click();

  await expect(page.getByTestId('diff-new')).toContainText('Untracked note.');
  await expect(page.getByTestId('diff-ribbons').locator('[data-kind="added"]')).toHaveCount(1);
});

test('collapses unchanged lines and expands them on both sides from the bar', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /app\.ts/ })
    .nth(1)
    .click();

  const oldSide = page.getByTestId('diff-old');
  const newSide = page.getByTestId('diff-new');
  await expect(oldSide.getByText('⋯ 8 unchanged lines')).toBeVisible();
  await expect(newSide.getByText('⋯ 8 unchanged lines')).toBeVisible();
  await expect(newSide).not.toContainText('for (let attempt');

  const bar = await newSide.getByText('⋯ 8 unchanged lines').boundingBox();
  expect(bar).not.toBeNull();
  await page.mouse.click((bar?.x ?? 0) + 40, (bar?.y ?? 0) + (bar?.height ?? 0) / 2);

  await expect(newSide.getByText('⋯ 8 unchanged lines')).toHaveCount(0);
  await expect(oldSide.getByText('⋯ 8 unchanged lines')).toHaveCount(0);
  await expect(newSide).toContainText('for (let attempt');
  await expect(oldSide).toContainText('for (let attempt');
});

test('names changes of a file that its lines do not show', async ({ openBurl, fixtureRepository }) => {
  const git = (...args: string[]) => execFileSync('git', ['-C', fixtureRepository, ...args]);
  git('config', 'core.autocrlf', 'false');
  git('config', 'user.name', 'Alice Example');
  git('config', 'user.email', 'alice@example.com');
  const file = path.join(fixtureRepository, 'endings.txt');
  await writeFile(file, 'one\ntwo\n');
  await writeFile(path.join(fixtureRepository, 'tool.sh'), 'echo\n');
  git('add', 'endings.txt', 'tool.sh');
  git('commit', '--quiet', '--message', 'Files', '--', 'endings.txt', 'tool.sh');
  await writeFile(file, 'one\r\ntwo\r\n');
  git('update-index', '--chmod=+x', 'tool.sh');

  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /endings\.txt/ }).click();
  await expect(page.getByText('only line endings: LF → CRLF')).toBeVisible();

  await list
    .getByRole('option', { name: /tool\.sh/ })
    .first()
    .click();
  await expect(page.getByText('now executable')).toBeVisible();
  await expect(page.getByText('No text changes')).toBeVisible();
});
