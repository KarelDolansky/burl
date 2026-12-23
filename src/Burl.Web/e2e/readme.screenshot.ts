import type { Page } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test } from './burl';

const imageDirectory = resolve(dirname(fileURLToPath(import.meta.url)), '../../../docs/images');

async function capture(page: Page, name: string): Promise<void> {
  await page.mouse.move(0, 0);
  await page.screenshot({ path: join(imageDirectory, `${name}.png`), animations: 'disabled', caret: 'hide' });
}

test('changes', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /app\.ts/ })
    .last()
    .click();
  await expect(page.getByTestId('side-by-side-diff')).toBeVisible();
  await expect(page.getByTestId('diff-new')).toContainText('export const draft = true;');
  await expect(page.getByTestId('diff-new')).not.toContainText('for (let attempt');

  await capture(page, 'changes');
});

test('overview', async ({ openBurl, fixtureRepository }) => {
  execFileSync('git', ['stash', 'push', '--quiet', '--message', 'Try a cache', '--', 'README.md'], {
    cwd: fixtureRepository,
  });
  const page = await openBurl([fixtureRepository]);
  const overview = page.getByRole('region', { name: 'Overview' });
  await expect(overview.getByRole('region', { name: 'Last commits' })).toBeVisible();
  await expect(overview.getByRole('region', { name: 'Stashes' })).toBeVisible();

  await capture(page, 'overview');
});

test('history', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await page.getByRole('link', { name: 'History' }).click();
  await page
    .getByRole('listbox', { name: 'Commits' })
    .getByRole('option', { name: /Merge branch 'feature\/retry-backoff'/ })
    .click();
  const detail = page.getByRole('region', { name: 'Commit detail' });
  await expect(detail.getByRole('heading')).toHaveText("Merge branch 'feature/retry-backoff'");

  await capture(page, 'history');
});

test('annotate', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await page.getByRole('link', { name: 'Files' }).click();
  const tree = page.getByRole('tree', { name: 'Files' });
  await tree.getByRole('treeitem', { name: 'src', exact: true }).click();
  await tree.getByRole('treeitem', { name: 'app.ts' }).click();
  await page.getByRole('tab', { name: 'Annotate' }).click();
  await expect(page.getByTestId('annotate-text')).toContainText('export async function run');

  await capture(page, 'annotate');
});

test('compare', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+6');
  await page.getByRole('button', { name: 'First revision' }).click();
  await page
    .getByRole('dialog', { name: 'Compare from a branch or revision' })
    .getByRole('group', { name: 'Tags' })
    .getByRole('option', { name: /^v0\.1\.0/ })
    .click();
  await page.getByRole('button', { name: 'Second revision' }).click();
  await page
    .getByRole('dialog', { name: 'Compare with a branch or revision' })
    .getByRole('group', { name: 'Branches' })
    .getByRole('option', { name: /^main/ })
    .click();
  const files = page.getByRole('listbox', { name: 'Files of the comparison' });
  await files.getByRole('option', { name: /app\.ts/ }).dblclick();
  await expect(page.getByRole('region', { name: 'Diff of the commit file' })).toContainText('attempts');

  await capture(page, 'compare');
});

test.describe('dark', () => {
  test.use({ colorScheme: 'dark' });

  test('high contrast', async ({ openBurl, fixtureRepository }) => {
    const page = await openBurl([fixtureRepository]);
    await page
      .getByRole('listbox', { name: 'Changed files' })
      .getByRole('option', { name: /app\.ts/ })
      .last()
      .click();
    await page.keyboard.press('Control+Comma');
    await page.getByLabel('Contrast', { exact: true }).selectOption('High');
    await page.getByRole('button', { name: 'Close the settings' }).click();
    await expect(page.getByTestId('diff-new')).toContainText('export const draft = true;');
    await expect(page.getByTestId('diff-new')).not.toContainText('for (let attempt');

    await capture(page, 'high-contrast');
  });

  test('unified diff', async ({ openBurl, fixtureRepository }) => {
    const page = await openBurl([fixtureRepository]);
    await page
      .getByRole('listbox', { name: 'Changed files' })
      .getByRole('option', { name: /app\.ts/ })
      .first()
      .click();
    await page.getByRole('radiogroup', { name: 'Layout' }).getByRole('radio', { name: 'Unified' }).click();
    await expect(page.getByTestId('unified-diff')).toContainText('export const version = 1;');
    await expect(page.getByTestId('unified-diff')).not.toContainText('for (let attempt');

    await capture(page, 'unified-dark');
  });
});
