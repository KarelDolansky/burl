import { expect, test } from './burl';

test('browses the tree, previews a file and follows its history across a rename', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+3');

  const tree = page.getByRole('tree', { name: 'Files' });
  await tree.getByRole('treeitem', { name: 'src', exact: true }).click();
  await tree.getByRole('treeitem', { name: 'helpers.ts' }).click();

  await expect(page.getByTestId('file-preview')).toContainText('export const maxDelay = 10_000;');

  await page.getByRole('tab', { name: 'History' }).click();
  const commits = page.getByRole('listbox', { name: 'Commits' });
  await expect(commits.getByRole('option')).toHaveText([/Rename util to helpers/, /Add retry queue/]);

  await commits.getByRole('option', { name: /Rename util to helpers/ }).click();
  const diff = page.getByRole('region', { name: 'Diff of the revision' });
  await expect(diff).toContainText('renamed from src/util.ts');
  await expect(page.getByTestId('diff-new')).toContainText('export const maxDelay = 10_000;');

  await page.reload();
  await expect(
    page.getByRole('listbox', { name: 'Commits' }).getByRole('option', { selected: true }),
  ).toContainText('Rename util to helpers');
  await expect(
    page.getByRole('tree', { name: 'Files' }).getByRole('treeitem', { selected: true }),
  ).toHaveText(/helpers\.ts/);
});

test('shows the files of another revision', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+3');
  const tree = page.getByRole('tree', { name: 'Files' });
  await tree.getByRole('treeitem', { name: 'src', exact: true }).click();
  await expect(tree.getByRole('treeitem', { name: 'helpers.ts' })).toBeVisible();

  await page.getByRole('button', { name: 'HEAD' }).click();
  const picker = page.getByRole('dialog', { name: 'Show the files at a branch or revision' });
  await picker.getByRole('combobox').fill('Back off exponentially');
  await expect(picker.getByRole('group', { name: 'Recent commits' }).getByRole('option')).toHaveCount(1);
  await picker.getByRole('combobox').press('Enter');

  await expect(tree.getByRole('treeitem', { name: 'util.ts' })).toBeVisible();
  await expect(tree.getByRole('treeitem', { name: 'helpers.ts' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: /^[0-9a-f]{7}$/ })).toBeVisible();
  await page.getByRole('button', { name: 'HEAD' }).click();
  await expect(tree.getByRole('treeitem', { name: 'helpers.ts' })).toBeVisible();
});
