import { execFileSync } from 'node:child_process';
import { join } from 'node:path';
import { expect, test } from './burl';

test('opens the repository of a later launch in the running instance', async ({
  openBurl,
  launchBurlAgain,
  fixtureRepository,
  workDirectory,
}) => {
  const page = await openBurl([fixtureRepository]);
  const tabs = page.getByRole('navigation', { name: 'Repositories' });
  await expect(tabs.getByRole('link', { name: 'fixture' })).toBeVisible();
  const second = join(workDirectory, 'second');
  execFileSync('git', ['init', '--quiet', second]);

  const later = await launchBurlAgain([second]);

  expect(later).toEqual({ exitCode: 0, stderr: '' });
  await expect(tabs.getByRole('link', { name: 'second' })).toBeVisible();
  await expect(tabs.getByRole('link', { name: 'fixture' })).toBeVisible();
});
