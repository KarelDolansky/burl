import { test as base, type Page } from '@playwright/test';
import { execFileSync, spawn, type ChildProcess } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';

const repositoryRoot = resolve(dirname(fileURLToPath(import.meta.url)), '../../..');
const executable =
  process.env['BURL_EXE'] ??
  join(
    repositoryRoot,
    'src/Burl.Host/bin/Release/net10.0',
    process.platform === 'win32' ? 'burl.exe' : 'burl',
  );

/** Builds the fixture repository (scripts/make-fixture-repo.sh) in a new temp directory. */
function makeFixtureRepository(directory: string): string {
  const repository = join(directory, 'fixture');
  execFileSync('bash', [join(repositoryRoot, 'scripts/make-fixture-repo.sh'), repository], {
    stdio: 'ignore',
  });
  return repository;
}

/** Starts Burl for `args` with its own config and state directories; resolves with the start URL. */
async function startBurl(
  args: string[],
  directory: string,
): Promise<{ process: ChildProcess; startUrl: string }> {
  const child = spawn(executable, [...args, '--print-start-url'], {
    env: {
      ...process.env,
      Burl__Paths__ConfigDirectory: join(directory, 'config'),
      Burl__Paths__StateDirectory: join(directory, 'state'),
    },
    stdio: ['ignore', 'pipe', 'inherit'],
  });
  const startUrl = await new Promise<string>((resolveUrl, reject) => {
    child.once('error', reject);
    child.once('exit', (code) => {
      reject(new Error(`burl exited with code ${String(code)} before printing the start URL`));
    });
    createInterface({ input: child.stdout }).once('line', resolveUrl);
  });
  return { process: child, startUrl };
}

interface BurlFixtures {
  /** A fresh copy of the fixture repository. */
  fixtureRepository: string;
  /** Starts Burl with the given arguments and opens its UI in the page. */
  openBurl: (args: string[]) => Promise<Page>;
}

export const test = base.extend<BurlFixtures & { workDirectory: string }>({
  workDirectory: async ({}, use) => {
    const directory = mkdtempSync(join(tmpdir(), 'burl-e2e-'));
    await use(directory);
    rmSync(directory, { recursive: true, force: true });
  },
  fixtureRepository: async ({ workDirectory }, use) => {
    await use(makeFixtureRepository(workDirectory));
  },
  openBurl: async ({ page, workDirectory }, use) => {
    const started: ChildProcess[] = [];
    await use(async (args) => {
      const burl = await startBurl(args, workDirectory);
      started.push(burl.process);
      await page.goto(burl.startUrl);
      return page;
    });
    for (const child of started) {
      child.kill();
    }
  },
});

export { expect } from '@playwright/test';
