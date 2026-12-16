import { expect, test } from './burl';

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
