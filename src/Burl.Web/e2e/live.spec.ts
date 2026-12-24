import { execFileSync } from 'node:child_process';
import { appendFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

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

  await expect(page.getByTestId('diff-new')).toContainText('Edited elsewhere.');
  await expect(list.getByText(/^Untracked\s*2$/)).toBeVisible();
});

test('shows a change made before the live updates started', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list).toBeVisible();

  let start: () => void = () => undefined;
  const started = new Promise<void>((resolve) => {
    start = resolve;
  });
  await page.route(/\/api\/repos\/\w+\/events$/, async (route) => {
    await started;
    await route.continue();
  });
  await page.reload();
  await expect(list.getByText(/^Untracked\s*1$/)).toBeVisible();

  writeFileSync(join(fixtureRepository, 'scratch.md'), 'A new note.\n');
  start();

  await expect(list.getByText(/^Untracked\s*2$/)).toBeVisible();
});

test('follows a branch switch made on the command line', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  execFileSync('git', ['switch', '--quiet', '-c', 'topic/live'], { cwd: fixtureRepository });

  await expect(page.getByRole('button', { name: 'topic/live' })).toBeVisible();
});

test('switching between views reads nothing again until something changes', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const views = page.getByRole('navigation', { name: 'Views' });
  const changes = page.getByRole('listbox', { name: 'Changed files' });
  const commits = page.getByRole('listbox', { name: 'Commits' });
  await expect(changes.getByText(/^Untracked\s*1$/)).toBeVisible();
  const reads: string[] = [];
  page.on('request', (request) => {
    if (/\/(status|refs|log|stashes)(\?|$)/.test(request.url())) {
      reads.push(request.url());
    }
  });

  await expect
    .poll(async () => {
      reads.length = 0;
      await views.getByRole('link', { name: 'History' }).click();
      await expect(commits.getByRole('option').first()).toBeVisible();
      await views.getByRole('link', { name: 'Changes' }).click();
      await expect(changes).toBeVisible();
      return reads;
    })
    .toEqual([]);

  writeFileSync(join(fixtureRepository, 'scratch.md'), 'A new note.\n');
  await expect(changes.getByText(/^Untracked\s*2$/)).toBeVisible();
  expect(reads).not.toEqual([]);
});
