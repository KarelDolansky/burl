import { execFileSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { basename, join } from 'node:path';
import { expect, savedTabs, test } from './burl';

function makeSecondRepository(workDirectory: string): string {
  const second = join(workDirectory, 'second');
  execFileSync('git', ['init', '--quiet', second]);
  writeFileSync(join(second, 'notes.txt'), 'one\n');
  execFileSync('git', ['-C', second, 'add', 'notes.txt']);
  execFileSync('git', [
    '-C',
    second,
    '-c',
    'user.name=Alice Example',
    '-c',
    'user.email=alice@example.com',
    'commit',
    '--quiet',
    '-m',
    'Initial',
  ]);
  writeFileSync(join(second, 'notes.txt'), 'two\n');
  return second;
}

/** The files of the commit messages being written. */
function savedDrafts(workDirectory: string): string {
  const directory = join(workDirectory, 'state', 'commit-drafts');
  return existsSync(directory)
    ? readdirSync(directory)
        .map((name) => readFileSync(join(directory, name), 'utf8'))
        .join('\n')
    : '';
}

test('a start without a repository restores the tabs, their views and the active tab', async ({
  openBurl,
  restartBurl,
  launchBurlAgain,
  fixtureRepository,
  workDirectory,
}) => {
  const second = makeSecondRepository(workDirectory);
  let page = await openBurl([fixtureRepository]);
  await page
    .getByRole('listbox', { name: 'Changed files' })
    .getByRole('option', { name: /README\.md/ })
    .click();
  await expect(page).toHaveURL(/change=/);
  expect(await launchBurlAgain([second])).toEqual({ exitCode: 0, stderr: '' });
  const tabs = page.getByRole('navigation', { name: 'Repositories' });
  await expect(tabs.getByRole('link', { name: 'second' })).toHaveAttribute('aria-current', 'page');
  await expect.poll(() => savedTabs(workDirectory)).toHaveLength(2);

  page = await restartBurl([], workDirectory);

  await expect(tabs.getByRole('list').getByRole('link')).toHaveText(['fixture', 'second']);
  await expect(tabs.getByRole('link', { name: 'second' })).toHaveAttribute('aria-current', 'page');
  await tabs.getByRole('link', { name: 'fixture' }).click();
  await expect(page).toHaveURL(/change=.*README/);
  await expect(
    page.getByRole('listbox', { name: 'Changed files' }).getByRole('option', { selected: true }),
  ).toContainText('README.md');
});

test('a start with a repository opens only it and offers the last session on the start page', async ({
  openBurl,
  restartBurl,
  launchBurlAgain,
  fixtureRepository,
  workDirectory,
}) => {
  const second = makeSecondRepository(workDirectory);
  await openBurl([fixtureRepository]);
  expect(await launchBurlAgain([second])).toEqual({ exitCode: 0, stderr: '' });
  await expect.poll(() => savedTabs(workDirectory)).toHaveLength(2);

  const page = await restartBurl([second], workDirectory);
  const tabs = page.getByRole('navigation', { name: 'Repositories' });
  await expect(tabs.getByRole('list').getByRole('link')).toHaveText(['second']);

  await page.getByRole('link', { name: 'Open a repository' }).click();
  await page.getByRole('button', { name: 'Reopen 2 tabs' }).click();

  await expect(tabs.getByRole('list').getByRole('link')).toHaveText(['second', 'fixture']);
  await page.getByRole('link', { name: 'Open a repository' }).click();
  await expect(page.getByRole('button', { name: /Reopen/ })).toHaveCount(0);
});

test('a start without a repository reports tabs whose folder is gone', async ({
  openBurl,
  restartBurl,
  launchBurlAgain,
  fixtureRepository,
  workDirectory,
}) => {
  const second = makeSecondRepository(workDirectory);
  const page = await openBurl([fixtureRepository]);
  expect(await launchBurlAgain([second])).toEqual({ exitCode: 0, stderr: '' });
  await expect.poll(() => savedTabs(workDirectory)).toHaveLength(2);
  await page.goto('about:blank');
  const saved = join(workDirectory, 'state', 'app-state.json');
  const state = JSON.parse(readFileSync(saved, 'utf8')) as { Tabs: { Path: string }[] };
  for (const tab of state.Tabs) {
    if (basename(tab.Path) === basename(second)) {
      tab.Path = `${tab.Path}-moved`;
    }
  }
  writeFileSync(saved, JSON.stringify(state));

  await restartBurl([], workDirectory);

  const notice = page.getByRole('status').filter({ hasText: 'could not be reopened' });
  await expect(notice).toContainText('second-moved');
  await expect(
    page.getByRole('navigation', { name: 'Repositories' }).getByRole('list').getByRole('link'),
  ).toHaveText(['fixture']);
  await notice.getByRole('button', { name: 'Dismiss' }).click();
  await expect(notice).toHaveCount(0);
});

test('a saved session with values of another version keeps the rest', async ({
  openBurl,
  restartBurl,
  fixtureRepository,
  workDirectory,
}) => {
  const page = await openBurl([fixtureRepository]);
  await expect.poll(() => savedTabs(workDirectory)).toHaveLength(1);
  await page.goto('about:blank');
  const saved = join(workDirectory, 'state', 'app-state.json');
  const state = JSON.parse(readFileSync(saved, 'utf8')) as { Tabs: { View: string }[]; Groups: unknown[] };
  state.Tabs.forEach((tab) => (tab.View = 'unknown-view'));
  state.Groups = [{ Id: 'a', Name: 'Work', Color: 'Purple', Collapsed: false }];
  writeFileSync(saved, JSON.stringify(state));

  await restartBurl([], workDirectory);

  await expect(page).toHaveURL(/\/repo\/[^/]+\/changes$/);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await expect(page.getByRole('status', { name: 'Damaged files' })).toContainText(
    'app-state.json: left out a part of Groups',
  );
});

/** The saved tab groups with the number of their tabs, for example `Work: 2, collapsed`. */
function savedGroups(workDirectory: string): string[] {
  try {
    const state = JSON.parse(readFileSync(join(workDirectory, 'state', 'app-state.json'), 'utf8')) as {
      Tabs: { GroupId: string | null }[];
      Groups: { Id: string; Name: string; Collapsed: boolean }[];
    };
    return state.Groups.map((group) => {
      const tabs = state.Tabs.filter((tab) => tab.GroupId === group.Id).length;
      return `${group.Name}: ${String(tabs)}, ${group.Collapsed ? 'collapsed' : 'expanded'}`;
    });
  } catch {
    return [];
  }
}

test('a commit message being written is there after a restart and after its tab was closed', async ({
  openBurl,
  restartBurl,
  workDirectory,
  fixtureRepository,
}) => {
  let page = await openBurl([fixtureRepository]);
  const message = page.getByRole('textbox', { name: 'Commit message' });
  const amend = page.getByRole('checkbox', { name: 'Amend last commit' });
  await message.fill('Describe the change\n\nNot finished');
  await amend.check();
  await expect.poll(() => savedDrafts(workDirectory)).toMatch(/Not finished[^]*"Commit"/);

  page = await restartBurl([], workDirectory);

  await expect(message).toHaveValue('Describe the change\n\nNot finished');
  await expect(amend).toBeChecked();
  await amend.uncheck();
  await message.fill('Describe it better');
  await page.keyboard.press('Control+w');
  await expect(message).toBeHidden();
  await page.keyboard.press('Control+Shift+T');
  await expect(message).toHaveValue('Describe it better');
  await expect(amend).not.toBeChecked();

  await message.fill('');
  await expect.poll(() => savedDrafts(workDirectory)).toBe('');
});

test('tabs can be grouped, and a group keeps its name, colour and state across a restart', async ({
  openBurl,
  restartBurl,
  launchBurlAgain,
  fixtureRepository,
  workDirectory,
}) => {
  const second = makeSecondRepository(workDirectory);
  let page = await openBurl([fixtureRepository]);
  expect(await launchBurlAgain([second])).toEqual({ exitCode: 0, stderr: '' });
  const tabs = page.getByRole('navigation', { name: 'Repositories' });
  const tabLinks = tabs.getByRole('list').getByRole('link');
  await expect(tabLinks).toHaveText(['fixture', 'second']);

  await tabs.getByRole('link', { name: 'second' }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Add to new group' }).click();
  const editor = page.getByRole('dialog', { name: 'Tab group' });
  await editor.getByRole('textbox', { name: 'Name' }).fill('Work');
  await editor.getByRole('radio', { name: 'Green' }).click();
  await expect(editor.getByRole('radio', { name: 'Green' })).toHaveAttribute('aria-checked', 'true');
  await editor.getByRole('textbox', { name: 'Name' }).press('Enter');
  await expect(editor).toHaveCount(0);

  await tabs.getByRole('link', { name: 'fixture' }).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Add to group “Work”' }).click();
  const group = tabs.getByRole('button', { name: 'Group Work, 2 tabs' });
  await expect(group).toHaveAttribute('aria-expanded', 'true');

  await group.click();
  await expect(group).toHaveAttribute('aria-expanded', 'false');
  await expect(tabLinks).toHaveCount(0);
  await expect.poll(() => savedGroups(workDirectory)).toEqual(['Work: 2, collapsed']);

  page = await restartBurl([], workDirectory);

  await expect(group).toHaveAttribute('aria-expanded', 'false');
  await group.click();
  await expect(tabLinks).toHaveText(['second', 'fixture']);
  await group.click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Edit group…' }).click();
  await expect(editor.getByRole('textbox', { name: 'Name' })).toHaveValue('Work');
  await expect(editor.getByRole('radio', { name: 'Green' })).toHaveAttribute('aria-checked', 'true');
  await editor.getByRole('textbox', { name: 'Name' }).press('Escape');

  await group.click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Ungroup' }).click();
  await expect(tabs.getByRole('button', { name: /^Group / })).toHaveCount(0);
  await expect(tabLinks).toHaveText(['second', 'fixture']);
  await expect.poll(() => savedGroups(workDirectory)).toEqual([]);
});
