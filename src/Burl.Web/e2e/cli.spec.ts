import { execFileSync } from 'node:child_process';
import { join } from 'node:path';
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

test('burl log <range> -- <path> opens the history limited to them', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  expect(await launchBurlAgain(['log', 'v0.1.0..v1.0.0', '--', 'src'], fixtureRepository)).toEqual({
    exitCode: 0,
    stderr: '',
  });

  await expect(page).toHaveURL(/\/history\?ref=v0\.1\.0\.\.v1\.0\.0&path=src$/);
  const list = page.getByRole('listbox', { name: 'Commits' });
  await expect(list.getByRole('option', { name: /Rename util to helpers/ })).toBeVisible();
  await expect(list.getByRole('option', { name: /Back off exponentially/ })).toBeVisible();
  await expect(list.getByRole('option', { name: /Describe back-off in the readme/ })).toHaveCount(0);
  await expect(list.getByRole('option', { name: /Add retry queue/ })).toHaveCount(0);
});

test('burl log with hundreds of paths shows the history and leaves room for it', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  const paths = Array.from({ length: 600 }, (_, index) => `docs/chapters/page-${String(index)}.md`);

  expect(await launchBurlAgain(['log', '--', 'src', ...paths], fixtureRepository)).toEqual({
    exitCode: 0,
    stderr: '',
  });

  const list = page.getByRole('listbox', { name: 'Commits' });
  await expect(list.getByRole('option', { name: /Add retry queue/ })).toBeVisible();
  await page.getByRole('button', { name: 'Clear all' }).click();
  await expect(page).toHaveURL(/\/history$/);
});

test('burl <path> <command> runs the command in another directory', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
  workDirectory,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  expect(
    await launchBurlAgain([join(fixtureRepository, 'src'), 'blame', 'helpers.ts'], workDirectory),
  ).toEqual({
    exitCode: 0,
    stderr: '',
  });

  await expect(page).toHaveURL(/\/files\?path=src%2Fhelpers\.ts&tab=annotate$/);
});

test('burl diff <a>...<b> opens the comparison from the merge base', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  expect(await launchBurlAgain(['diff', 'main...topic/unmerged'], fixtureRepository)).toEqual({
    exitCode: 0,
    stderr: '',
  });

  await expect(page).toHaveURL(/compare\?a=main&b=topic%2Funmerged&mode=three-dot/);
  const files = page.getByRole('listbox', { name: 'Files of the comparison' });
  await expect(files.getByRole('option')).toHaveCount(1);
  await expect(files.getByRole('option', { name: /guide\.md/ })).toBeVisible();
});

test('burl diff of a range with paths fails in the terminal and leaves the instance alone', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  const result = await launchBurlAgain(['diff', 'main..topic/unmerged', '--', 'docs'], fixtureRepository);

  expect(result.exitCode).toBe(1);
  expect(result.stderr).toContain('leave out the paths');
  await expect(page).toHaveURL(/\/changes/);
});

test('burl show <rev> opens the commit in the history', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  expect(await launchBurlAgain(['show', 'v1.0.0'], fixtureRepository)).toEqual({ exitCode: 0, stderr: '' });

  const detail = page.getByRole('region', { name: 'Commit detail' });
  await expect(detail.getByRole('heading')).toHaveText("Merge branch 'feature/retry-backoff'");
  const list = page.getByRole('listbox', { name: 'Commits' });
  await expect(list.getByRole('option').first()).toHaveAttribute('aria-selected', 'true');
  await expect(list.getByRole('option').first()).toContainText("Merge branch 'feature/retry-backoff'");
});

test('burl blame <file>:<line> annotates the file of HEAD at the line', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  expect(await launchBurlAgain(['blame', 'src/helpers.ts:9'], fixtureRepository)).toEqual({
    exitCode: 0,
    stderr: '',
  });

  await expect(page).toHaveURL(/\/files\?path=src%2Fhelpers\.ts&tab=annotate&line=9$/);
  await expect(page.getByRole('tab', { name: 'Annotate' })).toHaveAttribute('aria-selected', 'true');
  await expect(page.getByTestId('annotate-gutter').locator('[data-line="9"]')).toHaveAttribute(
    'aria-label',
    /^Line 9: Rename util to helpers/,
  );
});

test('burl log -L <range>:<file> opens the history of the lines like git log -L', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();

  expect(await launchBurlAgain(['log', '-L', '5,+3:helpers.ts'], join(fixtureRepository, 'src'))).toEqual({
    exitCode: 0,
    stderr: '',
  });

  await expect(page).toHaveURL(/\/files\?path=src%2Fhelpers\.ts&tab=lines&line=5&end=7$/);
  await expect(page.getByRole('tab', { name: 'Lines 5–7' })).toHaveAttribute('aria-selected', 'true');
  const subjects = execFileSync('git', ['log', '-L5,7:src/helpers.ts', '-s', '--format=%s'], {
    cwd: fixtureRepository,
    encoding: 'utf8',
  })
    .split('\n')
    .filter((line) => line !== '');
  expect(subjects).toContain('Add retry queue');
  const commits = page.getByRole('listbox', { name: 'Commits' });
  await expect(commits.getByRole('option')).toHaveCount(subjects.length);
  await expect(commits.getByRole('option')).toContainText(subjects);
});

test('burl blame of a line past the end fails in the terminal and leaves the instance alone', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  const before = page.url();

  const later = await launchBurlAgain(['blame', 'src/helpers.ts:99'], fixtureRepository);

  expect(later.exitCode).toBe(1);
  expect(later.stderr).toContain("'src/helpers.ts' has fewer than 99 lines in HEAD");
  expect(page.url()).toBe(before);
});

test('burl show with a range fails in the terminal and points to burl log', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  const before = page.url();

  const later = await launchBurlAgain(['show', 'v0.1.0..v1.0.0'], fixtureRepository);

  expect(later.exitCode).toBe(1);
  expect(later.stderr).toContain('use burl log v0.1.0..v1.0.0');
  expect(page.url()).toBe(before);
});
