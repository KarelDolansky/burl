import { expect, test } from './burl';

// The scale of the browser itself: the emulated `deviceScaleFactor` does not round borders to pixels of the display.
test.use({
  viewport: null,
  deviceScaleFactor: async ({}, use) => {
    await use(undefined);
  },
  launchOptions: async ({ launchOptions }, use) => {
    await use({
      ...launchOptions,
      args: [...(launchOptions.args ?? []), '--force-device-scale-factor=0.9', '--window-size=1280,720'],
    });
  },
});

test('the divider between the panes keeps a whole pixel on a display scaled down', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  const divider = page.getByRole('separator', { name: 'Resize panes' });
  const displayWidth = () =>
    divider.evaluate((element) => element.getBoundingClientRect().width * window.devicePixelRatio);
  expect(await page.evaluate(() => window.devicePixelRatio)).toBeCloseTo(0.9);

  // Anything narrower is lost at the positions where both of its edges round to the same pixel.
  expect(await displayWidth()).toBeCloseTo(1);
});
