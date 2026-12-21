import { execFileSync } from 'node:child_process';
import { expect, test } from './burl';

test('runs a command from the palette and goes to a branch', async ({ openBurl, fixtureRepository }) => {
  const tip = execFileSync('git', ['-C', fixtureRepository, 'rev-parse', 'topic/unmerged'], {
    encoding: 'utf8',
  }).trim();
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  await page.keyboard.press('Control+K');
  const palette = page.getByRole('dialog', { name: 'Commands' });
  await expect(palette.getByRole('option', { name: /Go to file/ })).toContainText('Ctrl+P');
  await palette.getByRole('combobox').fill('view hist');
  await expect(palette.getByRole('option').first()).toContainText('History');
  await palette.getByRole('combobox').press('Enter');

  await expect(palette).toBeHidden();
  await expect(page).toHaveURL(/\/history$/);

  await page.keyboard.press('Control+K');
  await palette.getByRole('combobox').fill('go to branch');
  await palette.getByRole('combobox').press('Enter');
  const picker = page.getByRole('dialog', { name: 'Go to a branch, tag or commit' });
  await picker.getByRole('combobox').fill('topic/unmerged');
  await picker.getByRole('group', { name: 'Branches' }).getByRole('option').first().click();

  await expect(page).toHaveURL(new RegExp(`/history\\?ref=topic%2Funmerged&commit=${tip}$`));
  await expect(
    page.getByRole('listbox', { name: 'Commits' }).getByRole('option', { selected: true }),
  ).toBeVisible();
});
