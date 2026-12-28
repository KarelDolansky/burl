import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, openDiffOptions, test } from './burl';

/** "Žluťoučký kůň" in windows-1250: not valid UTF-8, so Burl decodes it with the fallback encoding. */
const windows1250Text = Buffer.from([
  0x8e, 0x6c, 0x75, 0x9d, 0x6f, 0x75, 0xe8, 0x6b, 0xfd, 0x20, 0x6b, 0xf9, 0xf2, 0x0a,
]);

test('shows the detected encoding and decodes the file with a picked one', async ({
  openBurl,
  fixtureRepository,
}) => {
  writeFileSync(join(fixtureRepository, 'latin2.txt'), windows1250Text);
  const page = await openBurl([fixtureRepository]);

  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /latin2\.txt/ })
    .click();
  await expect(page.getByTestId('diff-new')).toBeVisible();
  const encoding = (await openDiffOptions(page)).getByRole('combobox', { name: 'Encoding' });
  await expect(encoding).toHaveAttribute('title', /fallback encoding/);
  await expect(page.getByTestId('diff-new')).not.toContainText('Žluťoučký kůň');

  await encoding.selectOption('windows-1250');
  await expect(page.getByTestId('diff-new')).toContainText('Žluťoučký kůň');
  await expect(encoding).toHaveAttribute('title', 'Encoding: windows-1250, picked for this file');

  await encoding.selectOption({ label: 'Detect automatically' });
  await expect(encoding).toHaveAttribute('title', /fallback encoding/);
  await expect(page.getByTestId('diff-new')).not.toContainText('Žluťoučký kůň');
});

test('a file with bytes that are not valid in its encoding is read-only until another one is picked', async ({
  openBurl,
  fixtureRepository,
}) => {
  const file = join(fixtureRepository, 'mixed.txt');
  const content = Buffer.concat([Buffer.from([0xef, 0xbb, 0xbf]), Buffer.from('one\ntwo '), windows1250Text]);
  writeFileSync(file, content);
  const page = await openBurl([fixtureRepository]);

  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /mixed\.txt/ })
    .click();
  const notice = page.getByRole('status').filter({ hasText: 'some bytes of this file are not valid utf-8' });
  await expect(notice).toBeVisible();
  await page.getByTestId('diff-new').getByText('one').click();
  await page.keyboard.type('x');
  await page.keyboard.press('Control+s');
  await expect(page.getByTestId('diff-new')).not.toContainText('x');
  expect(readFileSync(file).equals(content)).toBe(true);

  await (
    await openDiffOptions(page)
  )
    .getByRole('combobox', { name: 'Encoding' })
    .selectOption('windows-1250');
  await expect(notice).toBeHidden();
  await page.getByTestId('diff-new').getByText('two').click();
  await page.keyboard.press('Home');
  await page.keyboard.type('x');
  await page.keyboard.press('Control+s');
  await expect(() => {
    expect(readFileSync(file)).toHaveLength(content.length + 1);
  }).toPass();
  expect(readFileSync(file).subarray(-windows1250Text.length).equals(windows1250Text)).toBe(true);
});
