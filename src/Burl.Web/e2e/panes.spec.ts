import { expect, test } from './burl';

test('a smaller window keeps both panes, and only the main button drags the divider', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  const divider = page.getByRole('separator', { name: 'Resize panes' });
  const position = async () => (await divider.boundingBox())?.x ?? 0;
  await list.getByRole('option', { name: /README\.md/ }).click();
  await expect(page.getByTestId('diff-new')).toContainText('Work in progress.');

  const drag = async (button: 'left' | 'right', by: number) => {
    const box = await divider.boundingBox();
    if (box === null) {
      throw new Error('The divider is not visible.');
    }
    await page.mouse.move(box.x, box.y + box.height / 2);
    await page.mouse.down({ button });
    await page.mouse.move(box.x + by, box.y + box.height / 2, { steps: 5 });
    await page.mouse.up({ button });
  };

  const before = await position();
  await drag('right', 200);
  expect(await position()).toBe(before);
  await drag('left', 500);
  const wide = await position();
  expect(wide).toBeCloseTo(before + 500, -1);
  await expect(divider).toBeFocused();
  expect(await page.evaluate(() => getSelection()?.toString())).toBe('');

  await page.setViewportSize({ width: 640, height: 480 });
  await expect.poll(position).toBeLessThanOrEqual(640 - 160);
  await expect(list).toBeInViewport();

  await page.setViewportSize({ width: 1280, height: 720 });
  await expect.poll(position).toBe(wide);
});
