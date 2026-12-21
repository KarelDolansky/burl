import { expect, test } from './burl';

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
