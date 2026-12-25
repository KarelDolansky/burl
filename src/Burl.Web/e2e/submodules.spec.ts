import { execFileSync } from 'node:child_process';
import { writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

/** A repository whose submodule was moved to its older commit, which is not staged; the commits are newest first. */
function makeSubmodule(workDirectory: string): { repository: string; commits: string[] } {
  const git = (directory: string, ...args: string[]) =>
    execFileSync(
      'git',
      [
        ...['-c', 'user.name=Alice Example', '-c', 'user.email=alice@example.com'],
        ...['-c', 'protocol.file.allow=always', '-C', directory, ...args],
      ],
      { encoding: 'utf8' },
    ).trim();
  const library = join(workDirectory, 'library');
  const repository = join(workDirectory, 'app');
  git(workDirectory, 'init', '--quiet', '--initial-branch=main', library);
  for (const version of ['1', '2']) {
    writeFileSync(join(library, 'version.txt'), version);
    git(library, 'add', '--all');
    git(library, 'commit', '--quiet', '--no-verify', '-m', `Version ${version}`);
  }
  git(workDirectory, 'init', '--quiet', '--initial-branch=main', repository);
  git(repository, 'submodule', '--quiet', 'add', library, 'library');
  git(repository, 'commit', '--quiet', '--no-verify', '-m', 'Add the library');
  const commits = git(library, 'log', '--format=%H').split('\n');
  git(join(repository, 'library'), 'checkout', '--quiet', 'HEAD~1');
  return { repository, commits };
}

test('names the commits of a submodule in its diff and in the files', async ({ openBurl, workDirectory }) => {
  const { repository, commits } = makeSubmodule(workDirectory);
  const page = await openBurl([repository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });

  await list.getByRole('option', { name: /library/ }).click();
  await expect(page.getByText(`Submodule at commit ${commits[0] ?? ''}`)).toBeVisible();
  await expect(page.getByText(`Submodule at commit ${commits[1] ?? ''}`)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Stage this change' })).toBeHidden();
  await list.getByRole('button', { name: 'Stage library' }).click();
  await expect(list.getByText(/^Staged\s*1/)).toBeVisible();

  await page.getByRole('link', { name: 'Files' }).click();
  await page
    .getByRole('tree', { name: 'Files' })
    .getByRole('treeitem', { name: /library/ })
    .click();
  await expect(page.getByText(`Submodule at commit ${commits[0] ?? ''}`)).toBeVisible();
  await page.getByRole('tab', { name: 'Annotate' }).click();
  await expect(page.getByText(/^Submodule at commit .*: nothing to annotate\.$/)).toBeVisible();
  await expect(page.getByText('is not a file at')).toBeHidden();
  await page.getByRole('tab', { name: 'History' }).click();
  await expect(page.getByRole('listbox', { name: 'Commits' }).getByRole('option')).toHaveText([
    /Add the library/,
  ]);
});
