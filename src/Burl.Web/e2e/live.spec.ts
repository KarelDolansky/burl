import { execFileSync } from 'node:child_process';
import { appendFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

const liveUpdate = { timeout: 2_000 };

test('shows a change made by another program in the list and in the open diff', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /README\.md/ }).click();
  await expect(page.getByTestId('diff-new')).toContainText('Work in progress.');

  appendFileSync(join(fixtureRepository, 'README.md'), 'Edited elsewhere.\n');
  writeFileSync(join(fixtureRepository, 'scratch.md'), 'A new note.\n');

  await expect(page.getByTestId('diff-new')).toContainText('Edited elsewhere.', liveUpdate);
  await expect(list.getByText(/^Untracked\s*2$/)).toBeVisible(liveUpdate);
});

test('follows a branch switch made on the command line', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  execFileSync('git', ['switch', '--quiet', '-c', 'topic/live'], { cwd: fixtureRepository });

  await expect(page.getByText('topic/live', { exact: true })).toBeVisible(liveUpdate);
});
