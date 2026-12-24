import { execFileSync } from 'node:child_process';
import { writeFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Locator, Page } from '@playwright/test';
import { expect, openDiffOptions, test } from './burl';

async function selectChange(page: Page, name: RegExp, index = 0): Promise<void> {
  await page.getByRole('listbox', { name: 'Changed files' }).getByRole('option', { name }).nth(index).click();
  await expect(page.getByTestId('side-by-side-diff')).toBeVisible();
}

async function lineNumbers(side: Locator): Promise<number[]> {
  return (await side.locator('.line-numbers').allTextContents()).map(Number).filter((line) => line > 0);
}

test('the whitespace modes change which hunks git reports', async ({ openBurl, fixtureRepository }) => {
  writeFileSync(
    join(fixtureRepository, 'src/helpers.ts'),
    'export function delay(ms: number) {\n' +
      '  return new Promise((resolve) => setTimeout(resolve, ms * 2));\n' +
      '}\n\n' +
      'export function clamp(value: number, min: number,  max: number) {\n' +
      '  return Math.min(Math.max(value, min), max);\n' +
      '}  \n\n' +
      'export const maxDelay = 10_000;\n\n',
  );
  const page = await openBurl([fixtureRepository]);
  await selectChange(page, /helpers\.ts/);
  const whitespace = (await openDiffOptions(page)).getByRole('combobox', { name: 'Whitespace' });

  await expect(page.getByText('4 changes')).toBeVisible();
  await whitespace.selectOption({ label: 'Ignore trailing whitespace' });
  await expect(page.getByText('3 changes')).toBeVisible();
  await expect(page.getByText('Whitespace ignored')).toBeVisible();
  await whitespace.selectOption({ label: 'Ignore all whitespace' });
  await expect(page.getByText('2 changes')).toBeVisible();
  await whitespace.selectOption({ label: 'Ignore whitespace and blank lines' });
  await expect(page.getByText('1 change', { exact: true })).toBeVisible();
  await expect(page.getByTestId('diff-ribbons').locator('[data-kind]')).toHaveCount(1);
});

test('the highlight modes mark words, characters, whole lines or nothing', async ({
  openBurl,
  fixtureRepository,
}) => {
  writeFileSync(
    join(fixtureRepository, 'README.md'),
    '# Retry queue\n\nA smell library that retries failed jobs with back-off.\n\n## Usage\n\nCall `enqueue` with a job.\n',
  );
  const page = await openBurl([fixtureRepository]);
  await selectChange(page, /README\.md/);
  const newSide = page.getByTestId('diff-new');
  const highlight = (await openDiffOptions(page)).getByRole('combobox', {
    name: 'Intra-line highlighting',
  });
  const parts = newSide.locator('.burl-inline-modified');
  const lines = newSide.locator('.burl-line-modified');

  await expect(parts).toHaveText(['smell']);
  await highlight.selectOption({ label: 'Highlight characters' });
  await expect(parts).toHaveText(['e']);
  await highlight.selectOption({ label: 'Highlight lines' });
  await expect(parts).toHaveCount(0);
  await expect(lines).toHaveCount(1);
  await highlight.selectOption({ label: 'No highlighting' });
  await expect(parts).toHaveCount(0);
  await expect(lines).toHaveCount(0);
  await expect(page.getByTestId('diff-ribbons').locator('[data-kind]')).toHaveCount(1);
});

test('word wrap breaks a long line into several view lines', async ({ openBurl, fixtureRepository }) => {
  writeFileSync(join(fixtureRepository, 'long.txt'), `${'word '.repeat(600)}\nend\n`);
  const page = await openBurl([fixtureRepository]);
  await selectChange(page, /long\.txt/);
  const viewLines = page.getByTestId('diff-new').locator('.view-line');
  await expect(viewLines).toHaveCount(3);

  const option = (await openDiffOptions(page)).getByRole('checkbox', { name: 'Wrap long lines' });
  await option.click();
  await expect(option).toBeChecked();
  await expect.poll(() => viewLines.count()).toBeGreaterThan(5);
});

test('syntax highlighting colours tokens only when it is on', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await selectChange(page, /app\.ts/);
  const tokenClasses = () =>
    page
      .getByTestId('diff-new')
      .locator('.view-line span[class*="mtk"]')
      .evaluateAll(
        (spans) =>
          new Set(spans.flatMap((span) => [...span.classList].filter((name) => /^mtk\d+$/.test(name)))).size,
      );

  await expect.poll(tokenClasses).toBeGreaterThan(1);
  const option = (await openDiffOptions(page)).getByRole('checkbox', { name: 'Syntax highlighting' });
  await option.click();
  await expect(option).not.toBeChecked();
  await expect.poll(tokenClasses).toBe(1);
});

test('synchronised scrolling moves the other side only when it is on', async ({
  openBurl,
  fixtureRepository,
}) => {
  const original = Array.from({ length: 300 }, (_, index) => `line ${String(index + 1)}`);
  writeFileSync(join(fixtureRepository, 'lines.txt'), `${original.join('\n')}\n`);
  execFileSync('git', ['-C', fixtureRepository, 'add', 'lines.txt']);
  const changed = original.map((line, index) => (index === 250 ? 'line 251 changed' : line));
  writeFileSync(join(fixtureRepository, 'lines.txt'), `${changed.join('\n')}\n`);
  const page = await openBurl([fixtureRepository]);
  await selectChange(page, /lines\.txt/, 1);
  const oldSide = page.getByTestId('diff-old');
  const newSide = page.getByTestId('diff-new');
  await (await openDiffOptions(page)).getByRole('checkbox', { name: 'Collapse unchanged lines' }).click();
  await expect(oldSide.getByText('line 2', { exact: true })).toBeVisible();
  await expect(newSide.getByText('line 2', { exact: true })).toBeVisible();

  const top = async (side: Locator) => Math.min(...(await lineNumbers(side)));

  await newSide.locator('.view-lines').click();
  await page.keyboard.press('Control+End');
  await expect.poll(() => top(newSide)).toBeGreaterThan(200);
  await expect.poll(() => top(oldSide)).toBeGreaterThan(200);

  const sync = (await openDiffOptions(page)).getByRole('checkbox', { name: 'Scroll both sides together' });
  await sync.click();
  await expect(sync).not.toBeChecked();
  const oldTop = await top(oldSide);
  await newSide.locator('.view-lines').click();
  await page.keyboard.press('Control+Home');
  await expect.poll(() => top(newSide)).toBe(1);
  expect(await top(oldSide)).toBe(oldTop);
});

test('a side follows again after the other side was scrolled past its end', async ({
  openBurl,
  fixtureRepository,
}) => {
  const original = Array.from({ length: 100 }, (_, index) => `line ${String(index + 1)}`);
  writeFileSync(join(fixtureRepository, 'lines.txt'), `${original.join('\n')}\n`);
  execFileSync('git', ['-C', fixtureRepository, 'add', 'lines.txt']);
  const added = Array.from({ length: 200 }, (_, index) => `added ${String(index + 1)}`);
  writeFileSync(join(fixtureRepository, 'lines.txt'), `${[...original, ...added].join('\n')}\n`);
  const page = await openBurl([fixtureRepository]);
  await selectChange(page, /lines\.txt/, 1);
  const oldSide = page.getByTestId('diff-old');
  const newSide = page.getByTestId('diff-new');
  await (await openDiffOptions(page)).getByRole('checkbox', { name: 'Collapse unchanged lines' }).click();
  await expect(oldSide.getByText('line 2', { exact: true })).toBeVisible();

  const top = async (side: Locator) => Math.min(...(await lineNumbers(side)));

  await newSide.locator('.view-lines').click();
  await page.keyboard.press('Control+End');
  await expect.poll(() => top(newSide)).toBeGreaterThan(200);
  await page.keyboard.press('PageUp');
  await page.keyboard.press('PageUp');
  await page.keyboard.press('PageUp');
  await oldSide.locator('.view-lines').click();
  await page.keyboard.press('Control+Home');
  await expect.poll(() => top(oldSide)).toBe(1);
  await expect.poll(() => top(newSide)).toBe(1);
});

test('the context lines setting changes how much stays around a change', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await selectChange(page, /app\.ts/, 1);
  const newSide = page.getByTestId('diff-new');
  await expect(newSide.getByText('⋯ 8 unchanged lines')).toBeVisible();

  const options = await openDiffOptions(page);
  await options.getByRole('combobox', { name: 'Context lines' }).selectOption({ label: '2 context lines' });
  await expect(newSide.getByText('⋯ 10 unchanged lines')).toBeVisible();

  await options.getByRole('checkbox', { name: 'Collapse unchanged lines' }).click();
  await expect(newSide.getByText(/unchanged lines/)).toHaveCount(0);
  await expect(options.getByRole('combobox', { name: 'Context lines' })).toHaveCount(0);

  await page.keyboard.press('Escape');
  await expect(options).toBeHidden();
  await expect(page.getByRole('button', { name: 'Diff options' })).toBeFocused();
});
