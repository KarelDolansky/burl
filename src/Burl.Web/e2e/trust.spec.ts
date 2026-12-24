import { execFileSync } from 'node:child_process';
import { existsSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './burl';

/** Sets a repository-local core.fsmonitor that would create `marker` if git ran it. */
function configureMarkerCommand(repository: string, workDirectory: string): string {
  const marker = join(workDirectory, 'fsmonitor-ran');
  const script = join(workDirectory, 'fsmonitor.cjs');
  writeFileSync(script, `require('node:fs').writeFileSync(${JSON.stringify(marker)}, '');\n`);
  const command = `"${process.execPath.replaceAll('\\', '/')}" "${script.replaceAll('\\', '/')}"`;
  execFileSync('git', ['-C', repository, 'config', 'core.fsmonitor', command]);
  return marker;
}

test('asks to trust a repository whose config defines commands and keeps it restricted until then', async ({
  openBurl,
  fixtureRepository,
  workDirectory,
}) => {
  const marker = configureMarkerCommand(fixtureRepository, workDirectory);
  const page = await openBurl([fixtureRepository]);

  const prompt = page.getByRole('region', { name: 'Trust this repository?' });
  await expect(prompt).toContainText('core.fsmonitor');
  await expect(
    page.getByRole('listbox', { name: 'Changed files' }).getByRole('option').first(),
  ).toBeVisible();
  expect(existsSync(marker)).toBe(false);

  await prompt.getByRole('button', { name: 'Keep restricted' }).click();
  const banner = page.getByRole('status').filter({ hasText: 'Restricted mode' });
  await expect(banner).toBeVisible();
  await expect(prompt).toBeHidden();

  await page.reload();
  await expect(banner).toBeVisible();
  expect(existsSync(marker)).toBe(false);

  await banner.getByRole('button', { name: 'Review…' }).click();
  await prompt.getByRole('button', { name: 'Trust repository' }).click();
  await expect(prompt).toBeHidden();
  await expect(banner).toBeHidden();

  const repositories = (await (
    await page.request.get(new URL('/api/repos', page.url()).toString())
  ).json()) as { trust: { isTrusted: boolean } }[];
  expect(repositories.map((repository) => repository.trust.isTrusted)).toEqual([true]);
});

test('asks when a command is added to the config of an open repository, and does not run it', async ({
  openBurl,
  fixtureRepository,
  workDirectory,
}) => {
  const page = await openBurl([fixtureRepository]);
  const files = page.getByRole('listbox', { name: 'Changed files' }).getByRole('option');
  await expect(files.first()).toBeVisible();
  const prompt = page.getByRole('region', { name: 'Trust this repository?' });
  await expect(prompt).toBeHidden();

  const marker = configureMarkerCommand(fixtureRepository, workDirectory);

  await expect(prompt).toContainText('core.fsmonitor');
  await expect(files.first()).toBeVisible();
  expect(existsSync(marker)).toBe(false);
});
