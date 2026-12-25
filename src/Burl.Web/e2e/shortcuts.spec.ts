import { execFileSync } from 'node:child_process';
import { writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

function makeSecondRepository(workDirectory: string): string {
  const second = join(workDirectory, 'second');
  execFileSync('git', ['init', '--quiet', second]);
  writeFileSync(join(second, 'notes.txt'), 'one\n');
  execFileSync('git', ['-C', second, 'add', 'notes.txt']);
  execFileSync('git', [
    '-C',
    second,
    '-c',
    'user.name=Alice Example',
    '-c',
    'user.email=alice@example.com',
    'commit',
    '--quiet',
    '-m',
    'Initial',
  ]);
  return second;
}

test('opens, switches, closes and reopens tabs from the keyboard', async ({
  openBurl,
  fixtureRepository,
  workDirectory,
}) => {
  const second = makeSecondRepository(workDirectory);
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  const tabs = page.getByRole('navigation', { name: 'Repositories' });
  const active = tabs.locator('[aria-current="page"]');

  await page.keyboard.press('Control+o');
  const path = page.getByRole('textbox', { name: 'Repository path' });
  await expect(path).toBeFocused();
  await path.fill(second);
  await path.press('Enter');
  await expect(active).toHaveText('second');

  await page.keyboard.press('Control+Tab');
  await expect(active).toHaveText('fixture');
  await page.keyboard.press('Control+Tab');
  await expect(active).toHaveText('second');
  await page.keyboard.press('Control+Shift+Tab');
  await expect(active).toHaveText('fixture');
  await page.keyboard.press('Control+PageDown');
  await expect(active).toHaveText('second');
  await page.keyboard.press('Alt+1');
  await expect(active).toHaveText('fixture');
  await page.keyboard.press('Alt+9');
  await expect(active).toHaveText('second');

  await page.keyboard.press('Control+2');
  await expect(page).toHaveURL(/\/history/);
  await expect(page.getByRole('listbox', { name: 'Commits' })).toBeVisible();
  await page.keyboard.press('Control+w');
  await expect(tabs.getByRole('list').getByRole('link')).toHaveText(['fixture']);
  await expect(active).toHaveText('fixture');

  await page.keyboard.press('Control+Shift+T');
  await expect(active).toHaveText('second');
  await expect(page).toHaveURL(/\/history/);
  await page.keyboard.press('Alt+ArrowLeft');
  await expect(active).toHaveText('fixture');
});

test('a changed shortcut works at once and after a restart', async ({
  openBurl,
  restartBurl,
  fixtureRepository,
}) => {
  let page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.keyboard.press('Control+Comma');
  await expect(page.getByRole('heading', { name: 'Settings' })).toBeVisible();
  await page.getByRole('button', { name: 'Add a shortcut to History' }).click();
  const saved = page.waitForResponse(
    (response) =>
      response.request().method() === 'PUT' && response.url().endsWith('/api/settings/keyboard-shortcuts'),
  );
  await page.keyboard.press('Control+Shift+H');
  const history = page.getByRole('row', { name: /^History/ });
  await expect(history.getByText('Control+Shift+H')).toHaveCount(0);
  await expect(history.getByText('Ctrl+Shift+H')).toBeVisible();
  await expect(history.getByRole('button', { name: 'Reset History' })).toBeVisible();
  await page.getByRole('button', { name: 'Close the settings' }).click();
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.keyboard.press('Control+Shift+H');
  await expect(page).toHaveURL(/\/history/);
  await expect(page.getByRole('link', { name: 'History' })).toHaveAttribute('title', 'History (Ctrl+2)');

  expect((await saved).ok()).toBe(true);
  page = await restartBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+Shift+H');
  await expect(page).toHaveURL(/\/history/);
});

test('the shortcut of a view moves the focus into its list, and a closed palette gives it back', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.keyboard.press('Control+2');
  const commits = page.getByRole('listbox', { name: 'Commits' });
  await expect(commits).toBeFocused();
  await page.keyboard.press('ArrowDown');
  await expect(commits.getByRole('option', { selected: true })).toBeVisible();
  const url = page.url();

  await page.keyboard.press('Control+Shift+P');
  await expect(page.getByRole('dialog', { name: 'Commands' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(commits).toBeFocused();

  await page.getByRole('searchbox').first().focus();
  await page.keyboard.press('Control+2');
  await expect(commits).toBeFocused();
  expect(page.url()).toBe(url);

  await page.keyboard.press('Control+3');
  await expect(page.getByRole('tree', { name: 'Files' })).toBeFocused();
  await page.keyboard.press('Control+4');
  await expect(page.getByRole('listbox', { name: 'Branches, tags, worktrees and submodules' })).toBeFocused();
  await page.keyboard.press('Control+1');
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeFocused();
});

test('a held arrow key passes files without loading them', async ({ openBurl, fixtureRepository }) => {
  const names = Array.from({ length: 30 }, (_, index) => `held-${String(index).padStart(2, '0')}.txt`);
  for (const name of names) {
    writeFileSync(join(fixtureRepository, name), `text of ${name}\n`);
  }
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: 'held-00.txt' }).click();
  await expect(page.getByTestId('diff-new')).toContainText('text of held-00.txt');
  const loaded = new Set<string>();
  page.on('request', (request) => {
    const name = /held-\d\d\.txt/.exec(request.url())?.[0];
    if (name !== undefined) {
      loaded.add(name);
    }
  });

  for (let moves = 1; moves < names.length; moves++) {
    await page.keyboard.down('ArrowDown');
  }
  await page.keyboard.up('ArrowDown');

  await expect(list.getByRole('option', { name: 'held-29.txt', selected: true })).toBeVisible();
  await expect(page.getByTestId('diff-new')).toContainText('text of held-29.txt');
  expect(loaded).toContain('held-29.txt');
  expect(loaded.size).toBeLessThan(names.length / 2);
});
