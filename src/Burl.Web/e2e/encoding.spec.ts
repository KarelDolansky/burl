import { writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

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
  const encoding = page.getByRole('combobox', { name: 'Encoding' });
  await expect(encoding).toHaveAttribute('title', /fallback encoding/);
  await expect(page.getByTestId('diff-new')).not.toContainText('Žluťoučký kůň');

  await encoding.selectOption('windows-1250');
  await expect(page.getByTestId('diff-new')).toContainText('Žluťoučký kůň');
  await expect(encoding).toHaveAttribute('title', 'Encoding: windows-1250, picked for this file');

  await encoding.selectOption({ label: 'Detect automatically' });
  await expect(encoding).toHaveAttribute('title', /fallback encoding/);
  await expect(page.getByTestId('diff-new')).not.toContainText('Žluťoučký kůň');
});
