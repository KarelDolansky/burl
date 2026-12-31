import { execFileSync } from 'node:child_process';
import { chmodSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { expect, test } from './burl';

function status(repository: string): string[] {
  return execFileSync('git', ['-C', repository, 'status', '--porcelain', '--untracked-files=all'], {
    encoding: 'utf8',
  })
    .split('\n')
    .filter((line) => line !== '');
}

test('stages and unstages files from the keyboard, the row buttons and the group labels', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list.getByText(/^Unstaged\s*2/)).toBeVisible();

  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Space');

  await expect(list.getByText(/^Staged\s*3/)).toBeVisible();
  await expect(list.getByText(/^Unstaged\s*1/)).toBeVisible();
  expect(status(fixtureRepository)).toContain('M  README.md');

  await list.getByRole('option', { name: /README\.md/ }).hover();
  await list.getByRole('button', { name: 'Unstage README.md' }).click();
  await expect(list.getByText(/^Unstaged\s*2/)).toBeVisible();
  expect(status(fixtureRepository)).toContain(' M README.md');

  await list.getByRole('button', { name: 'Stage all untracked' }).click();
  await expect(list.getByText(/^Untracked/)).toBeHidden();
  expect(status(fixtureRepository)).toEqual(
    expect.arrayContaining(['A  scratch/more/idea.txt', 'A  scratch/todo.txt']),
  );

  await list.getByRole('button', { name: 'Unstage all' }).click();
  await expect(list.getByText(/^Staged/)).toBeHidden();
  expect(status(fixtureRepository).filter((line) => !line.startsWith(' ') && !line.startsWith('?'))).toEqual(
    [],
  );
});

test('discards the changes of a file after confirming and undoes the discard', async ({
  openBurl,
  fixtureRepository,
}) => {
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  const readme = join(fixtureRepository, 'README.md');
  const edited = readFileSync(readme, 'utf8');

  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Delete');
  const dialog = page.getByRole('alertdialog', { name: 'Discard changes?' });
  await expect(dialog).toContainText('README.md');
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Discard' }).click();

  const undo = page.getByRole('status').filter({ hasText: 'Discarded the changes of 1 file.' });
  await expect(undo).toBeVisible();
  await expect(list.getByRole('option', { name: /README\.md/ })).toBeHidden();
  expect(readFileSync(readme, 'utf8')).not.toBe(edited);

  await undo.getByRole('button', { name: 'Undo' }).click();
  await expect(list.getByRole('option', { name: /README\.md/ })).toBeVisible();
  await expect(undo).toBeHidden();
  expect(readFileSync(readme, 'utf8')).toBe(edited);
});

test('restores an earlier discard, but not over a later change', async ({ openBurl, fixtureRepository }) => {
  const readme = join(fixtureRepository, 'README.md');
  const edited = readFileSync(readme, 'utf8');
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Delete');
  await page
    .getByRole('alertdialog', { name: 'Discard changes?' })
    .getByRole('button', { name: 'Discard' })
    .click();
  const undo = page.getByRole('status').filter({ hasText: 'Discarded the changes of 1 file.' });
  await expect(undo).toBeVisible();
  await page.reload();
  await expect(list).toBeVisible();
  await expect(undo).toBeHidden();

  await page.getByRole('button', { name: 'Discarded…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Discarded changes' });
  const row = dialog.getByRole('listitem', { name: 'README.md' });
  writeFileSync(readme, 'changed since\n');
  await row.getByRole('button', { name: 'Restore' }).click();
  await expect(dialog.getByRole('alert')).toContainText('README.md');
  expect(readFileSync(readme, 'utf8')).toBe('changed since\n');

  git(fixtureRepository, 'restore', 'README.md');
  await row.getByRole('button', { name: 'Restore' }).click();
  await expect(dialog.getByText('There are no discarded changes to restore.')).toBeVisible();
  expect(readFileSync(readme, 'utf8')).toBe(edited);
});

/** Makes the records of all discards look like those of a Burl that was killed in the middle. */
function interruptDiscards(state: string): void {
  const discards = join(state, 'discarded');
  for (const id of readdirSync(discards)) {
    const path = join(discards, id, 'manifest.json');
    const manifest = JSON.parse(readFileSync(path, 'utf8')) as { files: object[] };
    const files = manifest.files.map((file) => ({ ...file, after: null }));
    writeFileSync(path, JSON.stringify({ ...manifest, complete: false, files }));
  }
}

test('offers the files of an interrupted discard', async ({ openBurl, fixtureRepository }) => {
  const readme = join(fixtureRepository, 'README.md');
  const edited = readFileSync(readme, 'utf8');
  const page = await openBurl([fixtureRepository]);
  await page.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Delete');
  await page
    .getByRole('alertdialog', { name: 'Discard changes?' })
    .getByRole('button', { name: 'Discard' })
    .click();
  await expect(
    page.getByRole('status').filter({ hasText: 'Discarded the changes of 1 file.' }),
  ).toBeVisible();
  const notice = page.getByRole('region', { name: 'Interrupted discard' });
  await expect(notice).toBeHidden();
  // A virus scanner can hold a new file on Windows.
  await expect(() => {
    interruptDiscards(join(dirname(fixtureRepository), 'state'));
  }).toPass();
  await page.reload();

  await expect(notice).toContainText('stopped while changes were being discarded. One file is not as before');
  await notice.getByRole('button', { name: 'Restore…' }).click();
  const row = page.getByRole('dialog', { name: 'Discarded changes' }).getByRole('listitem');
  await expect(row).toContainText('README.md');
  await expect(row).toContainText('(interrupted)');
  await row.getByRole('button', { name: 'Restore' }).click();
  await expect.poll(() => readFileSync(readme, 'utf8')).toBe(edited);
  await expect(notice).toBeHidden();
});

test('asks to trust a repository with a hook before changing it', async ({ openBurl, fixtureRepository }) => {
  const hooks = join(fixtureRepository, '.git', 'hooks');
  mkdirSync(hooks, { recursive: true });
  const hook = join(hooks, 'pre-commit');
  writeFileSync(hook, '#!/bin/sh\nexit 0\n');
  chmodSync(hook, 0o755);
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });

  await list.getByRole('option', { name: /README\.md/ }).click();
  await page.keyboard.press('Space');

  const dialog = page.getByRole('alertdialog', { name: 'Trust this repository to change it?' });
  await expect(dialog).toContainText('hooks/pre-commit');
  expect(status(fixtureRepository)).toContain(' M README.md');

  await dialog.getByRole('button', { name: 'Trust and continue' }).click();
  await expect(dialog).toBeHidden();
  await expect(list.getByText(/^Staged\s*3/)).toBeVisible();
  expect(status(fixtureRepository)).toContain('M  README.md');
});

function git(repository: string, ...args: string[]): string {
  return execFileSync('git', ['-C', repository, ...args], { encoding: 'utf8' }).trim();
}

/** Commits `notes.txt` as it is now, so the tests can change it against a known version. */
function commitNotes(repository: string): void {
  git(repository, 'add', 'notes.txt');
  git(
    repository,
    '-c',
    'user.name=Alice Example',
    '-c',
    'user.email=alice@example.com',
    'commit',
    '--quiet',
    '-m',
    'Add notes',
    '--',
    'notes.txt',
  );
}

test('commits the staged changes and amends the commit', async ({ openBurl, fixtureRepository }) => {
  git(fixtureRepository, 'config', 'user.name', 'Alice Example');
  git(fixtureRepository, 'config', 'user.email', 'alice@example.com');
  const parent = git(fixtureRepository, 'rev-parse', 'HEAD');
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  const box = page.getByRole('region', { name: 'Commit' });
  const message = box.getByRole('textbox', { name: 'Commit message' });
  await expect(box.getByRole('button', { name: 'Commit 2' })).toBeDisabled();

  await message.fill('Add the version\n\n#12 explains why.');
  await message.press('Control+Enter');

  await expect(box.getByRole('status')).toContainText('Add the version');
  await expect(list.getByText(/^Staged/)).toBeHidden();
  await expect(message).toHaveValue('');
  expect(git(fixtureRepository, 'log', '-1', '--format=%B')).toBe('Add the version\n\n#12 explains why.');
  expect(git(fixtureRepository, 'rev-parse', 'HEAD~1')).toBe(parent);

  await box.getByRole('checkbox', { name: 'Amend last commit' }).check();
  await expect(message).toHaveValue('Add the version\n\n#12 explains why.');
  await message.fill('Add the version number');
  await box.getByRole('button', { name: 'Amend' }).click();

  await expect(box.getByRole('status')).toContainText('Add the version number');
  expect(git(fixtureRepository, 'log', '-1', '--format=%s')).toBe('Add the version number');
  expect(git(fixtureRepository, 'rev-parse', 'HEAD~1')).toBe(parent);
});

test('amends only the commit that was the last one when Amend was chosen', async ({
  openBurl,
  fixtureRepository,
}) => {
  git(fixtureRepository, 'config', 'user.name', 'Alice Example');
  git(fixtureRepository, 'config', 'user.email', 'alice@example.com');
  const page = await openBurl([fixtureRepository]);
  const amend = page.getByRole('checkbox', { name: 'Amend last commit' });
  const message = page.getByRole('textbox', { name: 'Commit message' });
  const last = git(fixtureRepository, 'log', '-1', '--format=%s').trim();
  await amend.check();
  await expect(message).toHaveValue(new RegExp(`^${last}`));

  await page.keyboard.press('Control+2');
  await expect(page).toHaveURL(/history/);
  await page.keyboard.press('Control+1');
  await expect(amend).toBeChecked();
  await expect(message).toHaveValue(new RegExp(`^${last}`));

  git(fixtureRepository, 'commit', '--quiet', '-m', 'Made in a terminal');

  await expect(amend).not.toBeChecked();
  await expect(message).toHaveValue('');
});

test('undoes the last commit, and asks first when it is pushed', async ({ openBurl, fixtureRepository }) => {
  git(fixtureRepository, 'config', 'user.name', 'Alice Example');
  git(fixtureRepository, 'config', 'user.email', 'alice@example.com');
  const parent = git(fixtureRepository, 'rev-parse', 'HEAD');
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  const box = page.getByRole('region', { name: 'Commit' });
  const message = box.getByRole('textbox', { name: 'Commit message' });
  await message.fill('Add the version\n\nWith a body.');
  await message.press('Control+Enter');
  await expect(box.getByRole('status')).toContainText('Add the version');

  await message.fill('Next idea');
  await box.getByRole('button', { name: 'Undo last commit' }).click();

  await expect(message).toHaveValue('Add the version\n\nWith a body.\n\nNext idea');
  await expect(list.getByText(/^Staged/)).toBeVisible();
  await expect(box.getByRole('status')).toBeHidden();
  expect(git(fixtureRepository, 'rev-parse', 'HEAD')).toBe(parent);

  await message.fill('Add the version');
  await message.press('Control+Enter');
  await expect(box.getByRole('status')).toContainText('Add the version');
  git(fixtureRepository, 'update-ref', 'refs/remotes/origin/main', 'HEAD');
  await box.getByRole('button', { name: 'Undo last commit' }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Undo a pushed commit?' });
  await expect(dialog).toContainText('origin/main');
  expect(git(fixtureRepository, 'rev-parse', 'HEAD~1')).toBe(parent);
  await dialog.getByRole('button', { name: 'Undo the commit' }).click();

  await expect(message).toHaveValue('Add the version');
  expect(git(fixtureRepository, 'rev-parse', 'HEAD')).toBe(parent);
});

test('shows the output of a hook that refuses the commit and keeps the message', async ({
  openBurl,
  fixtureRepository,
}) => {
  git(fixtureRepository, 'config', 'user.name', 'Alice Example');
  git(fixtureRepository, 'config', 'user.email', 'alice@example.com');
  const hook = join(fixtureRepository, '.git', 'hooks', 'pre-commit');
  mkdirSync(join(fixtureRepository, '.git', 'hooks'), { recursive: true });
  writeFileSync(hook, '#!/bin/sh\necho "lint found 3 problems" >&2\nexit 1\n');
  chmodSync(hook, 0o755);
  const head = git(fixtureRepository, 'rev-parse', 'HEAD');
  const page = await openBurl([fixtureRepository]);
  const box = page.getByRole('region', { name: 'Commit' });
  const message = box.getByRole('textbox', { name: 'Commit message' });

  await message.fill('Blocked by the hook');
  await message.press('Control+Enter');
  await page
    .getByRole('alertdialog', { name: 'Trust this repository to change it?' })
    .getByRole('button', { name: 'Trust and continue' })
    .click();

  await expect(box.getByRole('alert')).toContainText('lint found 3 problems');
  await expect(message).toHaveValue('Blocked by the hook');
  expect(git(fixtureRepository, 'rev-parse', 'HEAD')).toBe(head);
});

test('stages and unstages single changes of a file from the diff', async ({
  openBurl,
  fixtureRepository,
}) => {
  const notes = join(fixtureRepository, 'notes.txt');
  writeFileSync(notes, 'one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\n');
  commitNotes(fixtureRepository);
  writeFileSync(notes, 'one\nTWO\nthree\nfour\nfive\nsix\nseven\nEIGHT\n');
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });

  await list.getByRole('option', { name: /notes\.txt/ }).click();
  await expect(page.getByText('2 changes')).toBeVisible();
  await page.keyboard.press('F7');
  await page.getByRole('button', { name: 'Stage this change' }).click();

  await expect(list.getByRole('option', { name: /notes\.txt/ })).toHaveCount(2);
  expect(git(fixtureRepository, 'diff', '--cached', '--unified=0', '--', 'notes.txt')).toContain('+TWO');
  expect(git(fixtureRepository, 'diff', '--unified=0', '--', 'notes.txt')).toContain('+EIGHT');
  expect(git(fixtureRepository, 'diff', '--unified=0', '--', 'notes.txt')).not.toContain('TWO');

  await list
    .getByRole('option', { name: /notes\.txt/ })
    .first()
    .click();
  await expect(page.getByText('1 change', { exact: true })).toBeVisible();
  await page.keyboard.press('F7');
  await page.keyboard.press('Alt+S');

  await expect(list.getByRole('option', { name: /notes\.txt/ })).toHaveCount(1);
  expect(git(fixtureRepository, 'diff', '--cached', '--', 'notes.txt')).toBe('');
});

test('the position stays among the changes that are left after staging the last one', async ({
  openBurl,
  fixtureRepository,
}) => {
  const notes = join(fixtureRepository, 'notes.txt');
  writeFileSync(notes, 'one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\n');
  commitNotes(fixtureRepository);
  writeFileSync(notes, 'one\nTWO\nthree\nFOUR\nfive\nsix\nseven\nEIGHT\n');
  const page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /notes\.txt/ })
    .click();
  await expect(page.getByText('3 changes')).toBeVisible();
  await page.keyboard.press('Shift+F7');
  await expect(page.getByText('Change 3 of 3')).toBeVisible();

  await page.keyboard.press('Alt+S');

  await expect(page.getByText('Change 2 of 2')).toBeVisible();
});

test('stages and unstages a change with the button on its ribbon', async ({
  openBurl,
  fixtureRepository,
}) => {
  const notes = join(fixtureRepository, 'notes.txt');
  writeFileSync(notes, 'one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\n');
  commitNotes(fixtureRepository);
  writeFileSync(notes, 'one\nTWO\nthree\nfour\nfive\nsix\nseven\nEIGHT\n');
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });

  await list.getByRole('option', { name: /notes\.txt/ }).click();
  await expect(page.getByText('2 changes')).toBeVisible();
  await page.getByRole('button', { name: 'Stage change 2' }).click();

  await expect(list.getByRole('option', { name: /notes\.txt/ })).toHaveCount(2);
  expect(git(fixtureRepository, 'diff', '--cached', '--unified=0', '--', 'notes.txt')).toContain('+EIGHT');
  expect(git(fixtureRepository, 'diff', '--cached', '--unified=0', '--', 'notes.txt')).not.toContain('TWO');
  expect(git(fixtureRepository, 'diff', '--unified=0', '--', 'notes.txt')).toContain('+TWO');

  await list
    .getByRole('option', { name: /notes\.txt/ })
    .first()
    .click();
  await expect(page.getByText('1 change', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Unstage change 1' }).click();

  await expect(list.getByRole('option', { name: /notes\.txt/ })).toHaveCount(1);
  expect(git(fixtureRepository, 'diff', '--cached', '--', 'notes.txt')).toBe('');
});

test('stages the lines selected in the diff', async ({ openBurl, fixtureRepository }) => {
  const notes = join(fixtureRepository, 'notes.txt');
  writeFileSync(notes, 'one\ntwo\nthree\nfour\n');
  commitNotes(fixtureRepository);
  writeFileSync(notes, 'one\nTWO\nTHREE\nfour\n');
  const page = await openBurl([fixtureRepository]);

  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /notes\.txt/ })
    .click();
  await page.locator('.monaco-editor').last().getByText('THREE', { exact: true }).click();
  await page.keyboard.press('Home');
  await page.keyboard.press('Shift+End');
  await page.getByRole('button', { name: 'Stage selected lines' }).click();

  await expect.poll(() => git(fixtureRepository, 'show', ':notes.txt')).toBe('one\ntwo\nthree\nTHREE\nfour');
});

test('unstages both sides of a rename', async ({ openBurl, fixtureRepository }) => {
  git(fixtureRepository, 'stash', 'push', '--quiet', '--include-untracked');
  git(fixtureRepository, 'mv', 'README.md', 'GUIDE.md');
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list.getByText(/^Staged\s*1/)).toBeVisible();

  await list.getByRole('option', { name: /GUIDE\.md/ }).hover();
  await list.getByRole('button', { name: 'Unstage GUIDE.md' }).click();

  await expect(list.getByText(/^Staged/)).toBeHidden();
  expect(status(fixtureRepository)).toEqual([' D README.md', '?? GUIDE.md']);
});

test('keeps the staged content of a file that is deleted, until its deletion is discarded or staged', async ({
  openBurl,
  fixtureRepository,
}) => {
  git(fixtureRepository, 'stash', 'push', '--quiet', '--include-untracked');
  const file = join(fixtureRepository, 'plan.txt');
  writeFileSync(file, 'only copy\n');
  git(fixtureRepository, 'add', 'plan.txt');
  rmSync(file);
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  const rows = list.getByRole('option', { name: /plan\.txt/ });
  await expect(rows).toHaveCount(2);

  await rows.first().hover();
  await list.getByRole('button', { name: 'Unstage plan.txt' }).click();
  await expect(page.getByRole('alert')).toContainText('discard the deletion');
  expect(status(fixtureRepository)).toEqual(['AD plan.txt']);

  await rows.last().click();
  await page.keyboard.press('Delete');
  await page.getByRole('alertdialog').getByRole('button', { name: 'Discard' }).click();
  await expect(rows).toHaveCount(1);
  expect(readFileSync(file, 'utf8')).toBe('only copy\n');

  await rows.hover();
  await list.getByRole('button', { name: 'Unstage plan.txt' }).click();
  await expect(list.getByText(/^Untracked\s*1/)).toBeVisible();
  expect(status(fixtureRepository)).toEqual(['?? plan.txt']);
});

test('stages one file after another without waiting', async ({ openBurl, fixtureRepository }) => {
  const names = ['q1.txt', 'q2.txt', 'q3.txt', 'q4.txt'];
  for (const name of names) {
    writeFileSync(join(fixtureRepository, name), `${name}\n`);
  }
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await expect(list.getByRole('option', { name: 'q4.txt' })).toBeVisible();

  await page.evaluate((files) => {
    for (const file of files) {
      document.querySelector<HTMLElement>(`button[aria-label="Stage ${file}"]`)?.click();
    }
  }, names);

  await expect
    .poll(() => status(fixtureRepository).filter((line) => /q\d\.txt/.test(line)))
    .toEqual(names.map((name) => `A  ${name}`));
});

test('Space pressed quickly passes over the files that are being staged', async ({
  openBurl,
  fixtureRepository,
}) => {
  const names = ['zz1.txt', 'zz2.txt', 'zz3.txt'];
  for (const name of names) {
    writeFileSync(join(fixtureRepository, name), `${name}\n`);
  }
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  await page.route('**/stage', async (route) => {
    await new Promise((resolve) => setTimeout(resolve, 400));
    await route.continue();
  });

  await list.getByRole('option', { name: 'zz2.txt' }).click();
  for (const next of ['zz3.txt', 'zz1.txt']) {
    await page.keyboard.press('Space');
    await expect(list.getByRole('option', { name: next })).toHaveAttribute('aria-selected', 'true');
  }
  await page.keyboard.press('Space');

  await expect
    .poll(() => status(fixtureRepository).filter((line) => /zz\d\.txt/.test(line)))
    .toEqual(names.map((name) => `A  ${name}`));
});

test('stages, discards and stashes several selected files', async ({ openBurl, fixtureRepository }) => {
  for (const name of ['m1.txt', 'm2.txt', 'm3.txt', 'm4.txt']) {
    writeFileSync(join(fixtureRepository, name), `${name}\n`);
  }
  const page = await openBurl([fixtureRepository]);
  const list = page.getByRole('listbox', { name: 'Changed files' });
  const option = (name: string) => list.getByRole('option', { name });

  await option('m1.txt').click();
  await option('m3.txt').click({ modifiers: ['Shift'] });
  await expect(list.getByRole('option', { selected: true })).toHaveCount(3);
  await option('m2.txt').click({ modifiers: ['ControlOrMeta'] });
  await expect(list.getByRole('option', { selected: true })).toHaveCount(2);
  await page.keyboard.press('Space');

  await expect.poll(() => status(fixtureRepository)).toContain('A  m1.txt');
  expect(status(fixtureRepository)).toEqual(expect.arrayContaining(['A  m3.txt', '?? m2.txt', '?? m4.txt']));

  await expect(option('m3.txt').getByTitle('Added')).toBeVisible();
  await option('m2.txt').click();
  await page.keyboard.press('Shift+ArrowDown');
  await expect(page.getByText(/2 selected/)).toBeVisible();
  await option('m2.txt').click({ button: 'right' });
  const menu = page.getByRole('menu', { name: '2 selected files' });
  await expect(menu.getByRole('menuitem', { name: 'Stage (2 selected)' })).toBeVisible();
  await menu.getByRole('menuitem', { name: 'Stash changes (2 selected)…' }).click();
  const stash = page.getByRole('dialog', { name: 'Stash the selected changes' });
  await expect(stash).toContainText('Git copies what is staged in other files');
  await stash.getByRole('textbox').fill('Two files');
  await stash.getByRole('button', { name: 'Stash', exact: true }).click();

  await expect(option('m2.txt')).toBeHidden();
  expect(status(fixtureRepository).filter((line) => /m\d\.txt/.test(line))).toEqual([
    'A  m1.txt',
    'A  m3.txt',
  ]);
  const saved = execFileSync('git', ['-C', fixtureRepository, 'stash', 'list', '--format=%gs'], {
    encoding: 'utf8',
  });
  expect(saved.split('\n')[0]).toMatch(/: Two files$/);

  await option('m1.txt').click();
  await option('m3.txt').click({ modifiers: ['Shift'] });
  await page.keyboard.press('Space');
  await expect.poll(() => status(fixtureRepository)).toContain('?? m1.txt');
  await expect(option('m1.txt').getByTitle('Untracked')).toBeVisible();
  await option('m1.txt').click();
  await option('m3.txt').click({ modifiers: ['ControlOrMeta'] });
  await page.keyboard.press('Delete');
  const discard = page.getByRole('alertdialog', { name: 'Discard changes?' });
  await expect(discard.getByRole('listitem')).toHaveText(['m1.txt', 'm3.txt']);
  await discard.getByRole('button', { name: 'Discard' }).click();
  await expect(option('m1.txt')).toBeHidden();
  expect(status(fixtureRepository).filter((line) => /m\d\.txt/.test(line))).toEqual([]);
});

test('helps with the commit message: template, recent messages and the length of the first line', async ({
  openBurl,
  fixtureRepository,
}) => {
  writeFileSync(join(fixtureRepository, 'template.txt'), 'Why:\n# Explain the reason\n');
  execFileSync('git', ['-C', fixtureRepository, 'config', 'commit.template', 'template.txt']);
  const subjects = execFileSync('git', ['-C', fixtureRepository, 'log', '--no-merges', '-1', '--format=%s'], {
    encoding: 'utf8',
  }).trim();
  const page = await openBurl([fixtureRepository]);
  const message = page.getByRole('textbox', { name: 'Commit message' });
  await expect(message).toHaveValue('Why:');
  await expect(page.getByRole('button', { name: /^Commit \d/ })).toBeDisabled();

  await message.fill('x'.repeat(80));
  await expect(page.getByText('80/72')).toBeVisible();

  await page.getByRole('button', { name: 'Recent messages' }).click();
  await page.getByRole('menuitem', { name: subjects, exact: true }).click();
  await expect(message).toBeFocused();
  await expect(message).toHaveValue(new RegExp(`^${subjects}`));
});
