import { expect, preferencesSaved, test } from './burl';

test('theme and code font size from the settings apply at once', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.keyboard.press('Control+Comma');
  await page.getByLabel('Theme', { exact: true }).selectOption('Dark');
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  const size = page.getByLabel('Code font size', { exact: true });
  await size.fill('16');
  await size.press('Enter');
  await expect(page.getByRole('region', { name: 'External editor' })).toContainText('Files open in');
  await page.getByRole('button', { name: 'Close the settings' }).click();

  await page.getByRole('listbox', { name: 'Changed files' }).getByRole('option').first().dblclick();
  const line = page.getByTestId('diff-new').locator('.view-line').first();
  await expect(line).toHaveCSS('height', '24px');
});

test('the Slate dark theme tints the panels and stays after a reload', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  const html = page.locator('html');
  const panel = () => html.evaluate((root) => getComputedStyle(root).getPropertyValue('--panel').trim());

  await page.keyboard.press('Control+Comma');
  await page.getByLabel('Theme', { exact: true }).selectOption('Dark');
  await expect.poll(panel).toBe('#25282d');
  const saved = preferencesSaved(page, 'darkTheme', 'Slate');
  await page.getByLabel('Dark theme', { exact: true }).selectOption('Slate');
  await saved;
  await expect(html).toHaveAttribute('data-dark-theme', 'slate');
  await expect.poll(panel).toBe('#1d2433');

  await page.reload();
  await expect(html).toHaveAttribute('data-dark-theme', 'slate');
  await expect.poll(panel).toBe('#1d2433');
});
