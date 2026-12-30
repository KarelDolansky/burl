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

test('the start page and the settings show the installed version', async ({ openBurl, workDirectory }) => {
  const page = await openBurl([], workDirectory);
  const version = page.getByText(/^Burl \d+\.\d+\.\d+/);
  await expect(page.getByRole('heading', { name: 'Open a repository' })).toBeVisible();
  await expect(version).toBeVisible();

  await page.keyboard.press('Control+Comma');
  await expect(page.getByRole('heading', { name: 'Settings', exact: true })).toBeVisible();
  await expect(version).toBeVisible();
});

test('updates are checked from the start page, the settings and the command palette', async ({
  openBurl,
  workDirectory,
}) => {
  const page = await openBurl([], workDirectory);
  const bar = page.getByRole('status', { name: 'Update' });
  const answer = 'This build of Burl does not update itself.';
  const check = page.getByRole('button', { name: 'Check for updates', exact: true });

  await check.click();
  await expect(bar).toContainText(answer);
  await bar.getByRole('button', { name: 'Close' }).click();
  await expect(bar).toBeHidden();

  await page.keyboard.press('Control+Comma');
  await expect(page.getByRole('heading', { name: 'Settings', exact: true })).toBeVisible();
  await check.click();
  await expect(bar).toContainText(answer);
  await bar.getByRole('button', { name: 'Close' }).click();

  await page.keyboard.press('Control+KeyK');
  await page.keyboard.type('check for updates');
  await page.keyboard.press('Enter');
  await expect(bar).toContainText(answer);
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

test('the density, the font size, the accent and the contrast change the look at once', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const row = page.getByRole('listbox', { name: 'Changed files' }).getByRole('option').first();
  const height = async () => (await row.boundingBox())?.height;
  const html = page.locator('html');
  const token = (name: string) =>
    html.evaluate((root, property) => getComputedStyle(root).getPropertyValue(property).trim(), name);
  await expect(row).toBeVisible();
  expect(await height()).toBe(22);

  await page.keyboard.press('Control+Comma');
  await page.getByLabel('Theme', { exact: true }).selectOption('Light');
  await page.getByLabel('Accent colour', { exact: true }).selectOption('Teal');
  await expect.poll(() => token('--accent')).toBe('#0f7a85');
  await page.getByLabel('Contrast', { exact: true }).selectOption('High');
  await expect(html).toHaveAttribute('data-contrast', 'high');
  await expect.poll(() => token('--accent')).toBe('#0b4fc4');
  await page.getByLabel('Density', { exact: true }).selectOption('Comfortable');
  const size = page.getByLabel('Font size', { exact: true });
  await size.fill('15');
  await size.press('Enter');
  await page.getByRole('button', { name: 'Close the settings' }).click();

  await expect.poll(height).toBe(32);
  const tops = () =>
    page
      .getByRole('listbox', { name: 'Changed files' })
      .getByRole('option')
      .evaluateAll((options) => options.map((option) => option.getBoundingClientRect().top));
  await expect
    .poll(async () => {
      const [first = 0, second = 0] = await tops();
      return second - first;
    })
    .toBe(32);
});

test('the search finds settings, shortcuts and the settings of git', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+Comma');
  const search = page.getByRole('searchbox', { name: 'Search the settings' });
  await expect(search).toBeFocused();
  await expect(page.getByRole('region', { name: 'Keyboard shortcuts' })).toBeVisible();
  const sections = page.getByRole('region').getByRole('heading', { level: 2 });
  const nothing = page.getByText(/^No setting of Burl has/);
  await expect(nothing).toBeHidden();

  await page.keyboard.type('font size');
  await expect(sections).toHaveText(['Appearance']);
  await expect(page.getByLabel('Code font size', { exact: true })).toBeVisible();
  await expect(page.getByLabel('Theme', { exact: true })).toHaveCount(0);
  await page.getByLabel('Code font size', { exact: true }).focus();

  await page.keyboard.press('Control+Comma');
  await expect(search).toBeFocused();
  await page.keyboard.type('ctrl+w');
  await expect(page.getByRole('rowheader')).toHaveText(['Close tab']);

  await search.fill('core.pager');
  await expect(sections).toHaveCount(0);
  await expect(nothing).toBeVisible();

  await search.fill('sign tags');
  await expect(sections).toHaveText(['Git']);
  await page.getByRole('button', { name: 'Git settings…' }).click();
  await expect(page.getByRole('heading', { name: 'Git settings' })).toBeVisible();
  await expect(search).toHaveValue('sign tags');
  await expect(page.getByRole('form', { name: 'Sign tags' })).toBeVisible();
  await expect(page.getByRole('form', { name: 'Name', exact: true })).toHaveCount(0);

  await page.getByRole('button', { name: 'Close the git settings' }).click();
  await expect(search).toBeFocused();
  await page.getByRole('button', { name: 'Close the settings' }).click();
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
});

test('a new search shows its results from the top', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+Comma');
  await page
    .getByRole('button', { name: 'Add a shortcut to Settings', exact: true })
    .scrollIntoViewIfNeeded();
  await expect(page.getByLabel('Theme', { exact: true })).not.toBeInViewport();

  await page.getByRole('searchbox', { name: 'Search the settings' }).fill('the');

  await expect(page.getByLabel('Theme', { exact: true })).toBeInViewport();
});
