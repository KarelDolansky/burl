import { execFileSync } from 'node:child_process';
import { expect, test } from './burl';

/** The column of each commit's node in `git log --graph`, which draws one lane every two characters. */
function gitGraphLanes(repository: string): Map<string, number> {
  const output = execFileSync(
    'git',
    ['log', '--graph', '--topo-order', '--format=%x00%H', '--branches', '--remotes', '--tags', 'HEAD'],
    { cwd: repository, encoding: 'utf8', env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1', LC_ALL: 'C' } },
  );
  const lanes = new Map<string, number>();
  for (const line of output.split('\n')) {
    const [graph, id] = line.split('\0');
    if (graph !== undefined && id !== undefined) {
      lanes.set(id, graph.indexOf('*') / 2);
    }
  }
  return lanes;
}

test('draws the history of all refs as git log --graph does', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await page.getByRole('link', { name: 'History' }).click();

  const list = page.getByRole('listbox', { name: 'Commits' });
  const expected = gitGraphLanes(fixtureRepository);
  await expect(list.getByRole('option')).toHaveCount(expected.size);
  const rows = await list
    .getByRole('option')
    .evaluateAll((options) =>
      options.map(
        (option) =>
          [
            option.id.replace('commit-', ''),
            Number(option.querySelector('svg')?.getAttribute('data-lane')),
          ] as const,
      ),
    );
  const drawn = new Map<string, number>(rows);

  expect(drawn).toEqual(expected);
  await expect(list.getByRole('option').first()).toContainText('topic/unmerged');
});

test('shows a commit with its files and moves to its parents', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await expect(page.getByRole('listbox', { name: 'Changed files' })).toBeVisible();
  await page.keyboard.press('Control+2');

  const list = page.getByRole('listbox', { name: 'Commits' });
  await list.getByRole('option', { name: /Merge branch 'feature\/retry-backoff'/ }).click();

  const detail = page.getByRole('region', { name: 'Commit detail' });
  await expect(detail.getByRole('heading')).toHaveText("Merge branch 'feature/retry-backoff'");
  await expect(detail.getByText('v1.0.0')).toBeVisible();
  const files = detail.getByRole('listbox', { name: 'Files of the commit' });
  await expect(files.getByRole('option')).toHaveCount(2);
  await expect(files.getByRole('option', { name: /helpers\.ts/ })).toContainText('src/util.ts');

  await detail
    .getByRole('button', { name: /^[0-9a-f]{7}$/ })
    .nth(1)
    .click();

  await expect(detail.getByRole('heading')).toHaveText('Rename util to helpers');
  await expect(list.getByRole('option', { selected: true })).toContainText('Rename util to helpers');
  await list.press('ArrowDown');
  await expect(detail.getByRole('heading')).toHaveText('Back off exponentially');
  await page.reload();
  await expect(page.getByRole('region', { name: 'Commit detail' }).getByRole('heading')).toHaveText(
    'Back off exponentially',
  );
});

function revCount(repository: string, args: string[]): number {
  const output = execFileSync('git', ['rev-list', '--count', ...args], {
    cwd: repository,
    encoding: 'utf8',
    env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1', LC_ALL: 'C' },
  });
  return Number(output.trim());
}

test('limits the history by the branch tree and the filter bar', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await page.getByRole('link', { name: 'History' }).click();
  const list = page.getByRole('listbox', { name: 'Commits' });
  const tree = page.getByRole('listbox', { name: 'Branches and tags' });

  await tree.getByRole('option', { name: 'topic/unmerged' }).click();
  await expect(list.getByRole('option')).toHaveCount(revCount(fixtureRepository, ['topic/unmerged']));
  await tree.getByRole('option', { name: 'feature/retry-backoff' }).click({ modifiers: ['Control'] });
  const chips = page.getByRole('list', { name: 'Active filters' });
  await expect(chips.getByRole('button', { name: /^Remove / })).toHaveCount(2);
  await expect(chips.getByRole('button', { name: 'Remove Branch: topic/unmerged' })).toBeVisible();
  await expect(chips.getByRole('button', { name: 'Remove Branch: feature/retry-backoff' })).toBeVisible();

  await page.getByRole('toolbar', { name: 'Filters' }).getByRole('button', { name: /User/ }).click();
  await page.getByRole('checkbox', { name: /Bob Example <bob@example\.com>/ }).click();
  await page.keyboard.press('Escape');
  await expect(list.getByRole('option')).toHaveCount(
    revCount(fixtureRepository, ['--author=bob@example.com', 'topic/unmerged', 'feature/retry-backoff']),
  );

  await page.getByRole('searchbox', { name: 'Search messages, ids and authors' }).fill('readme');
  await expect(list.getByRole('option')).toHaveCount(1);
  await expect(list.getByRole('option')).toContainText('Describe back-off in the readme');

  await page.reload();
  await expect(page.getByRole('listbox', { name: 'Commits' }).getByRole('option')).toHaveCount(1);
  await page.getByRole('button', { name: 'Clear all' }).click();
  await expect(list.getByRole('option')).toHaveCount(
    revCount(fixtureRepository, ['--branches', '--remotes', '--tags', 'HEAD']),
  );
});

test('keeps favourite branches at the top of the tree', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await page.getByRole('link', { name: 'History' }).click();
  const tree = page.getByRole('listbox', { name: 'Branches and tags' });

  const saved = page.waitForResponse(
    (response) => response.request().method() === 'PUT' && response.url().endsWith('/favourites'),
  );
  await tree.getByRole('button', { name: 'Add topic/unmerged to favourites' }).click();
  await expect(tree.getByRole('button', { name: /^Favourites/ })).toBeVisible();
  expect((await saved).ok()).toBe(true);
  await page.reload();

  const favourite = page
    .getByRole('listbox', { name: 'Branches and tags' })
    .getByRole('button', { name: 'Remove topic/unmerged from favourites' });
  await expect(favourite).toHaveCount(2);
  await favourite.first().click();
  await expect(tree.getByRole('button', { name: /^Favourites/ })).toHaveCount(0);
});

test('shows the diffs of a commit file by file', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await page.getByRole('link', { name: 'History' }).click();
  await page
    .getByRole('listbox', { name: 'Commits' })
    .getByRole('option', { name: /Merge branch 'feature\/retry-backoff'/ })
    .click();
  const files = page.getByRole('listbox', { name: 'Files of the commit' });
  await files.getByRole('option').first().click();
  await files.press('Control+d');

  const diff = page.getByRole('region', { name: 'Diff of the commit file' });
  const first = (await files.getByRole('option', { selected: true }).getAttribute('id'))?.replace(
    'change-commit:',
    '',
  );
  await expect(diff.getByText(`· ${first ?? ''}`)).toBeVisible();
  await expect(page).toHaveURL(/file=/);
  await expect(page.getByRole('listbox', { name: 'Commits' })).toHaveCount(0);

  await files.getByRole('option').nth(1).dblclick();
  await expect(files.getByRole('option').nth(1)).toHaveAttribute('aria-selected', 'true');
  await expect(diff.getByText(`· ${first ?? ''}`)).toHaveCount(0);

  await diff.getByRole('button', { name: 'Back to the commits' }).click();
  await expect(page.getByRole('listbox', { name: 'Commits' })).toBeVisible();
  await expect(page).not.toHaveURL(/file=/);
});

test('a narrow list drops columns before the subject', async ({ openBurl, fixtureRepository }) => {
  const page = await openBurl([fixtureRepository]);
  await page.getByRole('link', { name: 'History' }).click();
  const list = page.getByRole('listbox', { name: 'Commits' });
  const row = list.getByRole('option', { name: /Back off exponentially/ });
  const shortId = row.getByText(/^[0-9a-f]{7}$/);
  await expect(shortId).toBeVisible();

  await page.setViewportSize({ width: 960, height: 600 });

  await expect(shortId).toBeHidden();
  const subject = await row.getByText('Back off exponentially').boundingBox();
  expect(subject?.width).toBeGreaterThan(80);
  await expect(row).toHaveAccessibleName(/Alice Example/);
});
