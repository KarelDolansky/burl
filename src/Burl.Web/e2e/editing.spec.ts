import { execFileSync } from 'node:child_process';
import { readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { answerLater } from '../src/test/answerLater';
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

  await editor.locator('.view-lines').click();
  await page.keyboard.press('Control+Home');
  await page.keyboard.type('// edited in Burl\n');
  await page.keyboard.press('Control+s');
  await expect
    .poll(() => readFile(file, 'utf8'))
    .toBe('// edited in Burl\r\nclass A\r\n{\r\n    int a;\n    int changed;\r\n}\r\n');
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

test('takes up a saved file where it was left, before the file is read again', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  const editor = page.getByTestId('diff-new');
  await list.getByRole('option', { name: /README\.md/ }).click();
  await expect(editor).toHaveAttribute('data-editable', 'true');
  await editor.locator('.view-lines').click();
  await page.keyboard.press('Control+Home');
  await page.keyboard.type('saved ');
  const { released, release } = answerLater();
  await page.route(/\/file\?/, async (route) => {
    if (route.request().method() === 'GET') {
      await released;
    }
    await route.fallback();
  });

  await page.keyboard.press('Control+s');
  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);
  await list
    .getByRole('option', { name: /app\.ts/ })
    .first()
    .click();
  await expect(editor).toHaveCount(0);
  await list.getByRole('option', { name: /README\.md/ }).click();

  await expect(editor).toContainText('saved ');
  await editor.locator('.view-lines').click();
  await page.keyboard.press('Control+Home');
  await page.keyboard.type('again ');
  release();
  await page.keyboard.press('Control+s');

  await expect
    .poll(() => readFile(path.join(fixtureRepository, 'README.md'), 'utf8'))
    .toMatch(/^again saved /);
  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);
  await expect(page.getByRole('alert').filter({ hasText: 'changed on disk' })).toHaveCount(0);
});

test('saves what is typed during a save, and stages only when the file is saved', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  const editor = page.getByTestId('diff-new');
  await list.getByRole('option', { name: /README\.md/ }).click();
  await expect(editor).toHaveAttribute('data-editable', 'true');
  await editor.locator('.view-lines').click();
  await page.keyboard.press('Control+Home');
  const { released, release } = answerLater();
  await page.route(/\/file\?/, async (route) => {
    if (route.request().method() === 'PUT') {
      await released;
    }
    await route.fallback();
  });

  await page.keyboard.type('one ');
  await page.keyboard.press('Control+s');
  await expect(page.getByRole('button', { name: 'Saving…' })).toBeVisible();
  await page.keyboard.type('two ');
  await page.keyboard.press('Control+s');
  await list.getByRole('option', { name: /README\.md/ }).hover();
  await list.getByRole('button', { name: 'Stage README.md' }).click();
  release();

  await expect
    .poll(() => execFileSync('git', ['-C', fixtureRepository, 'show', ':README.md'], { encoding: 'utf8' }))
    .toMatch(/^one two /);
  await expect(page.getByLabel('Unsaved changes')).toHaveCount(0);
  await expect(page.getByRole('alert').filter({ hasText: 'changed on disk' })).toHaveCount(0);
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

test('keeps the edit when a merge is cancelled, and the merge when another file is looked at', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.getByTestId('diff-new').locator('.view-lines').click();
  await page.keyboard.press('Control+End');
  await page.keyboard.type('Mine.');
  const file = path.join(fixtureRepository, 'README.md');
  const onDisk = (await readFile(file, 'utf8')).replace('# Retry queue', '# Retry queue v2');
  await writeFile(file, onDisk);
  const mergeButton = page.getByRole('button', { name: 'Merge…' });
  await mergeButton.click();
  const merge = page.getByRole('region', { name: 'Merge README.md' });
  // The lines are wider than the narrow pane, so their centre can lie outside it.
  await merge
    .getByTestId('merge-result')
    .locator('.view-lines')
    .click({ position: { x: 10, y: 10 } });
  await page.keyboard.press('Control+a');
  await page.keyboard.type('Unfinished merge');

  await list
    .getByRole('option', { name: /app\.ts/ })
    .last()
    .click();
  await expect(merge).toHaveCount(0);
  await list.getByRole('option', { name: /README\.md/ }).click();
  await expect(merge.getByTestId('merge-result')).toContainText('Unfinished merge');
  await merge.getByRole('button', { name: 'Cancel' }).click();

  const editor = page.getByTestId('diff-new');
  await expect(editor).toContainText('Mine.');
  await expect(editor).not.toContainText('Unfinished merge');
  await expect(mergeButton).toBeVisible();
  expect(await readFile(file, 'utf8')).toBe(onDisk);
});

test('keeps the cursor while typing goes on after a jump to a change', async ({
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
  await expect(editor).toHaveAttribute('data-editable', 'true');
  await editor.locator('.view-lines').click();
  await page.keyboard.press('F7');
  await page.keyboard.press('Control+Home');

  const refreshes: string[] = [];
  page.on('response', (response) => {
    if (response.url().includes('/diff/hunks-for-buffer')) {
      refreshes.push(response.url());
    }
  });
  const words = ['alpha', 'beta', 'gamma', 'delta'];
  for (const [index, word] of words.entries()) {
    await page.keyboard.type(`${word}\n`);
    await expect.poll(() => refreshes.length).toBeGreaterThan(index);
  }
  // A new old side must not move the cursor either.
  const oldSide = page.getByTestId('diff-old');
  const staged = await oldSide.textContent();
  execFileSync('git', ['-C', fixtureRepository, 'reset', '--quiet', '--', 'src/app.ts']);
  await expect(oldSide).not.toHaveText(staged ?? '');
  await page.keyboard.type('epsilon\n');
  await page.keyboard.press('Control+s');

  await expect
    .poll(() => readFile(path.join(fixtureRepository, 'src', 'app.ts'), 'utf8'))
    .toMatch(/^alpha\nbeta\ngamma\ndelta\nepsilon\nimport/);
});

test('keeps the cursor while new lines are typed at a collapsed region', async ({
  openBurl,
  fixtureRepository,
}) => {
  const file = path.join(fixtureRepository, 'long.txt');
  const lines = Array.from({ length: 60 }, (_, index) => `line ${String(index + 1)}`);
  await writeFile(file, `${lines.join('\n')}\n`);
  execFileSync('git', ['-C', fixtureRepository, 'add', 'long.txt']);
  await writeFile(file, `${lines.join('\n')}\nlast\n`);
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /long\.txt/ })
    .last()
    .click();
  const editor = page.getByTestId('diff-new');
  await expect(editor.locator('.burl-collapsed-bar')).toHaveCount(1);
  await editor.getByText('line 1', { exact: true }).click();
  await page.keyboard.press('End');

  for (const word of ['one', 'two', 'three']) {
    const refresh = page.waitForResponse(/\/diff\/hunks-for-buffer/);
    await page.keyboard.type(`\n${word}`);
    await refresh;
    // Monaco folds again a moment after the text changed.
    await page.waitForTimeout(400);
  }
  await page.keyboard.press('Control+s');

  await expect.poll(() => readFile(file, 'utf8')).toMatch(/^line 1\none\ntwo\nthree\nline 2\n/);
});

test('keeps the cursor in a region that folds only after typing began', async ({
  openBurl,
  fixtureRepository,
}) => {
  const file = path.join(fixtureRepository, 'long.txt');
  const lines = Array.from({ length: 60 }, (_, index) => `line ${String(index + 1)}`);
  await writeFile(file, `${lines.join('\n')}\n`);
  execFileSync('git', ['-C', fixtureRepository, 'add', 'long.txt']);
  await writeFile(file, `${lines.join('\n')}\nlast\n`);
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /long\.txt/ })
    .last()
    .click();
  // The bar is there at once, the fold only when typing pauses. Playwright's own polling would miss the time between.
  await page.waitForFunction(
    () => document.querySelector('[data-testid="diff-new"] .burl-collapsed-bar') !== null,
  );
  const editor = page.getByTestId('diff-new');
  const box = await editor.boundingBox();
  await page.mouse.click((box?.x ?? 0) + 120, (box?.y ?? 0) + 10);
  await page.keyboard.press('End');
  await page.keyboard.type('\none', { delay: 60 });
  // Monaco folds a moment after the last key.
  await page.waitForTimeout(1000);
  await page.keyboard.type('\ntwo');
  await page.keyboard.press('Control+s');

  await expect.poll(() => readFile(file, 'utf8')).toMatch(/^line 1\none\ntwo\nline 2\n/);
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

test('keeps the highlighted words in place while lines are typed above them', async ({
  openBurl,
  fixtureRepository,
}) => {
  const file = path.join(fixtureRepository, 'values.txt');
  const text = (changed: string) =>
    Array.from({ length: 400 }, (_, index) =>
      index % 100 === 10 || index >= 300 ? `value ${String(index)} ${changed}` : `value ${String(index)}`,
    ).join('\n') + '\n';
  await writeFile(file, text('old'));
  execFileSync('git', ['-C', fixtureRepository, 'add', 'values.txt']);
  await writeFile(file, text('new'));
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /values\.txt/ })
    .last()
    .click();
  const editor = page.getByTestId('diff-new');
  const words = editor.locator('.burl-inline-modified');
  await expect(editor).toHaveAttribute('data-editable', 'true');
  await expect(words.first()).toHaveText('new');
  await editor.locator('.view-lines').click();
  await page.keyboard.press('Control+End');
  await expect.poll(() => words.count()).toBeGreaterThan(5);
  expect(new Set(await words.allTextContents())).toEqual(new Set(['new']));
  await page.keyboard.press('Control+Home');
  await expect(editor.locator('.view-line').first()).toHaveText('value 0');
  await expect(words.first()).toHaveText('new');
  const { released, release } = answerLater();
  await page.route(/\/diff\/hunks-for-buffer/, async (route) => {
    await released;
    await route.fallback();
  });
  const asked = page.waitForRequest(/\/diff\/hunks-for-buffer/);

  await page.keyboard.type('first\nsecond\n');
  await asked;

  await expect(editor.locator('.view-line').first()).toHaveText('first');
  expect(new Set(await words.allTextContents())).toEqual(new Set(['new']));
  release();
  await expect(editor.locator('.burl-line-added')).toHaveCount(2);
  await expect(words.first()).toHaveText('new');
  expect(new Set(await words.allTextContents())).toEqual(new Set(['new']));
});
