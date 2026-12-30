import type { Page } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { readFileSync, rmSync, writeFileSync } from 'node:fs';
import { basename, join } from 'node:path';
import { expect, test, userGitConfig } from './burl';

/** The value that git itself reads in a repository, or undefined when it has none. */
function gitReads(workDirectory: string, repository: string, key: string): string | undefined {
  try {
    return execFileSync('git', ['config', '--get', key], {
      cwd: repository,
      env: { ...process.env, GIT_CONFIG_GLOBAL: userGitConfig(workDirectory) },
      encoding: 'utf8',
    }).trimEnd();
  } catch {
    return undefined;
  }
}

async function openGitSettings(page: Page): Promise<void> {
  await page.keyboard.press('Control+KeyK');
  await page.keyboard.type('git settings');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { name: 'Git settings' })).toBeVisible();
}

test('a setting for all repositories is written only with Save, and undone byte for byte', async ({
  openBurl,
  workDirectory,
}) => {
  const file = userGitConfig(workDirectory);
  const before = '# Mine\n[user]\n\tname = Alex Novak # at work\n[alias]\n\tlg = !git log --graph\n';
  writeFileSync(file, before);
  const page = await openBurl([], workDirectory);
  await openGitSettings(page);
  // Whatever the test writes goes to its own file. Windows has two names for its folder, so only the end is compared.
  await expect(page.getByText('Changes go to')).toContainText(join(basename(workDirectory), basename(file)));
  const row = page.getByRole('form', { name: 'Name', exact: true });

  await row.getByLabel('Name').fill('Robin Marsh');
  await row.getByRole('button', { name: 'Cancel' }).click();
  await expect(row.getByLabel('Name')).toHaveValue('Alex Novak');
  await row.getByLabel('Name').fill('Robin Marsh');
  expect(readFileSync(file, 'utf8')).toBe(before);
  await row.getByRole('button', { name: 'Save' }).click();

  const notice = page.getByRole('region', { name: 'Changed' });
  await expect(notice).toContainText('“Name” is now: Robin Marsh');
  await expect(notice).toContainText('# at work');
  expect(gitReads(workDirectory, workDirectory, 'user.name')).toBe('Robin Marsh');

  await expect(row.getByLabel('Name')).toBeFocused();

  await notice.getByRole('button', { name: 'Undo' }).click();
  await expect(notice).toBeHidden();
  await expect(page.getByLabel('Search the settings')).toBeFocused();
  await expect(row.getByLabel('Name')).toHaveValue('Alex Novak');
  expect(readFileSync(file, 'utf8')).toBe(before);
});

test('a repository has its own value instead of the one for all, until it is removed', async ({
  openBurl,
  workDirectory,
  fixtureRepository,
}) => {
  writeFileSync(
    userGitConfig(workDirectory),
    '[pull]\n\trebase = true\n[http "https://git.example/"]\n\textraHeader = Authorization: Basic c2VjcmV0\n',
  );
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await openGitSettings(page);
  const scope = page.getByRole('group', { name: 'Whose settings' });
  await expect(scope.getByRole('button', { name: 'This repository: fixture' })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
  const row = page.getByRole('form', { name: 'When both sides have new commits' });
  await expect(row).toContainText('All repositories');

  await row.getByRole('combobox').selectOption('Merge them');
  await row.getByRole('button', { name: 'Save' }).click();
  await expect(row).toContainText('This repository');
  await expect(row).toContainText('instead of Rebase my commits');
  expect(gitReads(workDirectory, fixtureRepository, 'pull.rebase')).toBe('false');

  const all = page.getByRole('region', { name: /^All settings/ });
  await expect(all).toContainText('secret: hidden');
  await expect(page.locator('body')).not.toContainText('c2VjcmV0');

  await scope.getByRole('button', { name: 'All my repositories' }).click();
  await expect(row.getByRole('combobox')).toHaveValue('true');
  await scope.getByRole('button', { name: 'This repository: fixture' }).click();
  await expect(row.getByRole('combobox')).toHaveValue('false');

  await row.getByRole('button', { name: 'Remove' }).click();
  await expect(row.getByRole('combobox')).toHaveValue('true');
  await expect(row).toContainText('All repositories');
  expect(gitReads(workDirectory, fixtureRepository, 'pull.rebase')).toBe('true');
});

test('a commit without a name and e-mail asks for them', async ({ openBurl, workDirectory }) => {
  writeFileSync(userGitConfig(workDirectory), '[user]\n\tuseConfigOnly = true\n');
  const repository = join(workDirectory, 'orchard');
  execFileSync('git', ['init', '--quiet', repository]);
  writeFileSync(join(repository, 'apples.txt'), 'Gala\n');
  execFileSync('git', ['add', 'apples.txt'], { cwd: repository });
  const page = await openBurl([repository]);
  await page.getByRole('textbox', { name: 'Commit message' }).fill('Add the apples');
  await page.getByRole('button', { name: 'Commit 1' }).click();

  await page.getByRole('button', { name: 'Set name and e-mail…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Set your name and e-mail' });
  await expect(dialog.getByLabel('Name')).toBeFocused();
  await dialog.getByLabel('Name').fill('Robin Marsh');
  await dialog.getByLabel('E-mail').fill('robin@orchard.example');
  await dialog.getByLabel('Only for this repository').check();
  const lock = join(repository, '.git', 'config.lock');
  writeFileSync(lock, '');
  await dialog.getByLabel('E-mail').press('Enter');
  await expect(dialog.getByRole('alert')).toContainText('config.lock');
  await expect(dialog.getByLabel('Name')).toBeFocused();
  rmSync(lock);
  await page.keyboard.press('Enter');
  await expect(dialog).toBeHidden();
  await expect(page.getByText('Your name and e-mail are set now. Try it again.')).toBeFocused();

  await page.getByRole('button', { name: 'Commit 1' }).click();
  await expect
    .poll(() => {
      try {
        return execFileSync('git', ['log', '--format=%an <%ae>'], {
          cwd: repository,
          encoding: 'utf8',
          stdio: 'pipe',
        });
      } catch {
        return '';
      }
    })
    .toBe('Robin Marsh <robin@orchard.example>\n');
  expect(readFileSync(userGitConfig(workDirectory), 'utf8')).toBe('[user]\n\tuseConfigOnly = true\n');
});
