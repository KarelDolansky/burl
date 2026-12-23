import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Page } from '@playwright/test';
import { expect, test } from './burl';

/** Guards against starting a real editor of this machine when the stand-in is not configured. */
async function expectConfiguredEditor(page: Page): Promise<void> {
  const response = await page.request.get(new URL('/api/editor', page.url()).toString());
  expect(await response.json()).toMatchObject({ source: 'Setting', problem: null });
}

/** Configures a stand-in editor (node with a script) that records the arguments it was started with. */
function configureRecordingEditor(workDirectory: string): () => string[] | null {
  const record = join(workDirectory, 'editor-arguments.json');
  const script = join(workDirectory, 'recording-editor.cjs');
  writeFileSync(
    script,
    [
      "const { renameSync, writeFileSync } = require('node:fs');",
      'const record = process.argv[2];',
      'writeFileSync(`${record}.new`, JSON.stringify(process.argv.slice(3)));',
      'renameSync(`${record}.new`, record);',
      '',
    ].join('\n'),
  );
  mkdirSync(join(workDirectory, 'config'), { recursive: true });
  writeFileSync(
    join(workDirectory, 'config', 'settings.json'),
    JSON.stringify({
      Editor: { Command: `"${process.execPath}" "${script}" "${record}" {file} {line}` },
    }),
  );
  return () => (existsSync(record) ? (JSON.parse(readFileSync(record, 'utf8')) as string[]) : null);
}

test('opens the selected file at its change in the external editor', async ({
  openBurl,
  fixtureRepository,
  workDirectory,
}) => {
  const recorded = configureRecordingEditor(workDirectory);
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /README\.md/ }).click();
  await expect(page.getByTestId('diff-new')).toContainText('Work in progress.');
  await expectConfiguredEditor(page);

  await page.getByRole('button', { name: 'Open in external editor' }).click();

  await expect.poll(recorded).not.toBeNull();
  const [file, line] = recorded() ?? [];
  expect(file?.toLowerCase().endsWith(join('fixture', 'README.md').toLowerCase())).toBe(true);
  expect(line).toMatch(/^[1-9]\d*$/);
});

test('opens the file with F4 from the change list', async ({
  openBurl,
  fixtureRepository,
  workDirectory,
}) => {
  const recorded = configureRecordingEditor(workDirectory);
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /README\.md/ }).click();
  await expect(page.getByRole('button', { name: 'Open in external editor' })).toBeVisible();
  await expectConfiguredEditor(page);

  await page.keyboard.press('F4');

  await expect.poll(recorded).not.toBeNull();
});
