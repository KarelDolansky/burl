import { expect, test } from './burl';

test('git difftool shows the two versions of a file and goes on when Burl is closed', async ({
  openBurl,
  fixtureRepository,
  gitDifftool,
}) => {
  await openBurl([fixtureRepository]);

  const { page, exited } = await gitDifftool(fixtureRepository, 'README.md');

  await expect(page.getByText('README.md', { exact: true })).toBeVisible();
  await expect(page.getByText('Old → New')).toBeVisible();
  await expect(page.locator('.monaco-editor').first()).toBeVisible();
  await page.keyboard.press('F7');
  await expect(page.getByText('Change 1 of 1')).toBeVisible();
  await page.getByRole('button', { name: 'Done' }).click();

  await expect(page.getByText('You can close this tab.')).toBeVisible();
  expect(await exited).toBe(0);
});
