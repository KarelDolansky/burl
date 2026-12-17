import { expect, test } from './burl';

test('burl diff --staged selects the first staged change in the running instance', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list).toBeVisible();

  expect(await launchBurlAgain(['diff', '--staged'], fixtureRepository)).toEqual({ exitCode: 0, stderr: '' });

  await expect(page).toHaveURL(/staged=1/);
  await expect(list.getByRole('option', { name: /app\.ts/, selected: true })).toBeVisible();
  await expect(page.getByTestId('diff-new')).toContainText('export const version = 1;');
  await expect(page.getByTestId('diff-new')).not.toContainText('export const draft = true;');
});

test('burl diff <rev> -- <path> compares the working tree with the revision', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  expect(await launchBurlAgain(['diff', 'HEAD~1', '--', 'src'], fixtureRepository)).toEqual({
    exitCode: 0,
    stderr: '',
  });

  await expect(page.getByRole('status').filter({ hasText: 'Working tree vs HEAD~1' })).toContainText(
    'Limited to src',
  );
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list.getByText('Since HEAD~1')).toBeVisible();
  await expect(list.getByRole('option', { name: /README\.md/ })).toHaveCount(0);
  await list.getByRole('option', { name: /app\.ts/ }).click();
  await expect(page.getByTestId('diff-new')).toContainText('export const draft = true;');

  await page.getByRole('link', { name: 'Show all changes' }).click();
  await expect(list.getByRole('option', { name: /README\.md/ })).toBeVisible();
});

test('burl diff with an unknown revision fails in the terminal and leaves the instance alone', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  const before = page.url();

  const later = await launchBurlAgain(['diff', 'no-such-branch'], fixtureRepository);

  expect(later.exitCode).toBe(1);
  expect(later.stderr).toContain("'no-such-branch' is neither a revision nor a path");
  expect(page.url()).toBe(before);
});
