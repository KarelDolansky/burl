import { expect, preferencesSaved, test } from './burl';

test('opens the repository given on the command line and lists its changes', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);

  await expect(
    page.getByRole('navigation', { name: 'Repositories' }).getByRole('link', { name: 'fixture' }),
  ).toBeVisible();
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list.getByText(/^Staged\s*2$/)).toBeVisible();
  await expect(list.getByText(/^Unstaged\s*2$/)).toBeVisible();
  await expect(list.getByText(/^Untracked\s*1$/)).toBeVisible();

  await list
    .getByRole('option', { name: /app\.ts/ })
    .first()
    .click();
  await page.keyboard.press('ArrowDown');

  await expect(list.getByRole('option', { selected: true })).toContainText('new.ts');
  await expect(page).toHaveURL(/change=staged%3Asrc%2Fnew\.ts/);
});

test('lists the repository under Recent and reopens it from there', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.getByRole('button', { name: 'Close fixture' }).click();

  await expect(page.getByRole('heading', { name: 'Open a repository' })).toBeVisible();
  await page.getByRole('button', { name: /^fixture/ }).click();
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
});

test('groups the changes by directory and keeps the layout after a reload', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list.getByRole('option', { name: /app\.ts/ })).toHaveCount(2);

  const saved = preferencesSaved(page, 'changeListLayout', 'Tree');
  await page.getByRole('button', { name: 'Tree' }).click();
  await saved;
  const sourceDirectories = list.getByRole('button', { name: /^src \d/ });
  await expect(sourceDirectories).toHaveCount(2);
  await expect(list.getByRole('option', { name: /app\.ts/ }).first()).toContainText(/^Mapp\.ts$/);

  await sourceDirectories.first().click();
  await expect(sourceDirectories.first()).toHaveAttribute('aria-expanded', 'false');
  await expect(list.getByRole('option', { name: /app\.ts/ })).toHaveCount(1);

  await page.reload();
  await expect(page.getByRole('button', { name: 'Tree' })).toHaveAttribute('aria-pressed', 'true');
  await expect(list.getByRole('button', { name: /^src \d/, expanded: true })).toHaveCount(2);
});

test('compares a file with a tag chosen from its context menu', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list.getByText(/^Untracked\s*1$/)).toBeVisible();

  await list.getByRole('option', { name: /^\?/ }).click({ button: 'right' });
  await expect(page.getByRole('menuitem', { name: 'Compare with branch or revision…' })).toHaveAttribute(
    'aria-disabled',
    'true',
  );
  await page.keyboard.press('Escape');
  await expect(page.getByRole('menu')).toHaveCount(0);

  await list
    .getByRole('option', { name: /app\.ts/ })
    .last()
    .click();
  await page.keyboard.press('Shift+F10');
  await page.getByRole('menuitem', { name: 'Compare with branch or revision…' }).press('Enter');
  const picker = page.getByRole('dialog', { name: 'Compare src/app.ts with branch or revision' });
  await expect(picker.getByRole('group', { name: 'Branches' })).toContainText('feature/retry-backoff');
  await expect(picker.getByRole('group', { name: 'Recent commits of this file' })).toContainText(
    'Back off exponentially',
  );

  await page.keyboard.type('v0.1');
  await expect(picker.getByRole('option', { selected: true })).toContainText('v0.1.0');
  await page.keyboard.press('Enter');

  await expect(picker).toHaveCount(0);
  await expect(page).toHaveURL(
    /rev=[0-9a-f]{40,64}&label=v0\.1\.0&path=src%2Fapp\.ts&change=revision%3Asrc%2Fapp\.ts/,
  );
  await expect(page.getByRole('status').filter({ hasText: 'Working tree vs v0.1.0' })).toContainText(
    'Limited to src/app.ts',
  );
  await expect(list.getByText(/^Since v0\.1\.0\s*1$/)).toBeVisible();
  await expect(list.getByRole('option', { selected: true })).toContainText('app.ts');
  await expect(list).toBeFocused();
});

test('shows an overview of the repository until a file is selected', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const overview = page.getByRole('region', { name: 'Overview' });
  await expect(overview.getByRole('heading', { name: 'main' })).toBeVisible();
  await expect(overview.getByRole('region', { name: 'Last commits' }).getByRole('link')).toHaveCount(6);

  await overview.getByRole('link', { name: 'topic/unmerged' }).click();
  await expect(page.getByRole('button', { name: 'Remove Branch: topic/unmerged' })).toBeVisible();
  await expect(overview.getByRole('region', { name: 'Last commits' })).toBeHidden();
  await overview.getByRole('link', { name: /2 staged/ }).click();
  await page.getByRole('listbox', { name: 'Changed files' }).getByRole('option').first().click();

  await expect(page.getByTestId('diff-new')).toBeVisible();
  await expect(overview).toBeHidden();
});
