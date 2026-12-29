import { test as base, type Locator, type Page } from '@playwright/test';
import { execFileSync, spawn, type ChildProcess, type ChildProcessByStdio } from 'node:child_process';
import { cpSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import type { Readable } from 'node:stream';
import { fileURLToPath } from 'node:url';

const repositoryRoot = resolve(dirname(fileURLToPath(import.meta.url)), '../../..');
const executable =
  process.env['BURL_EXE'] ??
  join(
    repositoryRoot,
    'src/Burl.Host/bin/Release/net10.0',
    process.platform === 'win32' ? 'burl.exe' : 'burl',
  );

/** Copies the fixture repository into the directory of a test. */
function copyFixtureRepository(original: string, directory: string): string {
  const repository = join(directory, 'fixture');
  cpSync(original, repository, { recursive: true, preserveTimestamps: true, verbatimSymlinks: true });
  // The index knows the original files (inode, change time); this makes it match the copied ones.
  execFileSync('git', ['status', '--porcelain'], {
    cwd: repository,
    env: { ...process.env, GIT_OPTIONAL_LOCKS: '1' },
    stdio: 'ignore',
  });
  return repository;
}

/** Deletes a temp directory; Windows can keep it in use for a moment after a process has ended. */
function removeDirectory(directory: string): void {
  rmSync(directory, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
}

/** The config file that git in Burl has for all repositories in a test, in place of the one of who runs the tests. */
export function userGitConfig(workDirectory: string): string {
  return join(workDirectory, 'user.gitconfig');
}

/**
 * The environment that gives every Burl process of a test the same config and state directories and git config, with
 * GitHub access off so a test never reads the GitHub CLI's or the system keyring's sign-in.
 */
function burlEnvironment(directory: string): NodeJS.ProcessEnv {
  return {
    ...process.env,
    GIT_CONFIG_GLOBAL: userGitConfig(directory),
    Burl__Paths__ConfigDirectory: join(directory, 'config'),
    Burl__Paths__StateDirectory: join(directory, 'state'),
    Burl__GitHub__Enabled: 'false',
  };
}

/** Starts Burl for `args` in `cwd` with its own config and state directories; resolves with the start URL. */
async function startBurl(
  args: string[],
  directory: string,
  cwd?: string,
): Promise<{ process: ChildProcess; startUrl: string }> {
  const child = spawn(executable, [...args, '--print-start-url'], {
    cwd,
    env: burlEnvironment(directory),
    stdio: ['ignore', 'pipe', 'inherit'],
  });
  return { process: child, startUrl: await printedStartUrl(child) };
}

/** Runs a later launch of Burl, which hands its arguments to the running instance; resolves with how it ended. */
async function launchAgain(
  args: string[],
  directory: string,
  cwd: string | undefined,
): Promise<{ exitCode: number | null; stderr: string }> {
  const child = spawn(executable, args, {
    cwd,
    env: burlEnvironment(directory),
    stdio: ['ignore', 'ignore', 'pipe'],
  });
  let stderr = '';
  child.stderr.setEncoding('utf8').on('data', (chunk: string) => {
    stderr += chunk;
  });
  return await new Promise((resolveExit, reject) => {
    child.once('error', reject);
    child.once('close', (exitCode) => {
      resolveExit({ exitCode, stderr });
    });
  });
}

/**
 * Closes the open repositories through the API, which ends their git processes. Windows keeps a directory in use
 * while any process holds a handle in it, and terminating Burl would not end its child processes.
 */
async function closeRepositories(page: Page): Promise<void> {
  if (!page.url().startsWith('http')) {
    return;
  }
  const api = (path: string) => new URL(path, page.url()).toString();
  const response = await page.request.get(api('/api/repos'));
  const repositories = (await response.json()) as { id: string }[];
  for (const { id } of repositories) {
    const closed = await page.request.delete(api(`/api/repos/${id}`));
    if (!closed.ok()) {
      throw new Error(`Closing repository ${id} failed with ${String(closed.status())}`);
    }
  }
}

/**
 * Resolves with the next successful save of the preferences that has `value` for `name`. A preference change shows at
 * once and is saved in the background after the changes before it, so a test that reloads the page must wait for its
 * own save first.
 */
export async function preferencesSaved(page: Page, name: string, value: string): Promise<void> {
  const response = await page.waitForResponse(
    (candidate) =>
      candidate.request().method() === 'PUT' &&
      new URL(candidate.url()).pathname === '/api/settings/preferences' &&
      (candidate.request().postDataJSON() as Record<string, unknown>)[name] === value,
  );
  if (!response.ok()) {
    throw new Error(`Saving the preferences failed with ${String(response.status())}.`);
  }
}

/** The folders of the tabs that the next start restores. */
export function savedTabs(workDirectory: string): string[] {
  try {
    const state = JSON.parse(readFileSync(join(workDirectory, 'state', 'app-state.json'), 'utf8')) as {
      Tabs: { Path: string }[];
    };
    return state.Tabs.map((tab) => tab.Path);
  } catch {
    return [];
  }
}

/** Opens the options menu of the diff viewer; a click outside or Escape closes it. */
export async function openDiffOptions(page: Page): Promise<Locator> {
  await page.getByRole('button', { name: 'Diff options' }).click();
  return page.getByRole('dialog', { name: 'Diff options' });
}

/** Terminates Burl and waits until it has exited, so its log file is closed. */
async function stop(child: ChildProcess): Promise<void> {
  if (child.exitCode !== null || child.signalCode !== null) {
    return;
  }
  const exited = new Promise<void>((resolveExit) => {
    child.once('exit', () => {
      resolveExit();
    });
  });
  child.kill();
  await exited;
}

/** Resolves with the first line `child` prints, the start URL. */
async function printedStartUrl(child: ChildProcessByStdio<null, Readable, null>): Promise<string> {
  return await new Promise<string>((resolveUrl, reject) => {
    child.once('error', reject);
    child.once('exit', (code) => {
      reject(new Error(`burl exited with code ${String(code)} before printing the start URL`));
    });
    createInterface({ input: child.stdout }).once('line', resolveUrl);
  });
}

interface BurlFixtures {
  /** A fresh copy of the fixture repository. */
  fixtureRepository: string;
  /** Starts Burl in `cwd` and opens its UI in the page. Without arguments Burl opens the repository of `cwd`. */
  openBurl: (args: string[], cwd?: string) => Promise<Page>;
  /**
   * Ends the running Burl as closing its window does, with its repositories still open, then starts it again in
   * `cwd` with the same config and state directories and opens its UI in the page.
   */
  restartBurl: (args: string[], cwd?: string) => Promise<Page>;
  /** Launches Burl again while it runs, as a second `burl …` in `cwd` on the command line does. */
  launchBurlAgain: (args: string[], cwd?: string) => Promise<{ exitCode: number | null; stderr: string }>;
  /** Runs `git difftool` for a file with Burl as its tool and opens the tool's UI in a new page; `exited` resolves with git's exit code. */
  gitDifftool: (repository: string, path: string) => Promise<{ page: Page; exited: Promise<number | null> }>;
}

interface WorkerFixtures {
  /** The fixture repository (scripts/make-fixture-repo.sh), built once per worker: the script starts git many times. */
  originalFixtureRepository: string;
}

export const test = base.extend<
  BurlFixtures & { workDirectory: string; burlProcesses: ChildProcess[]; soundPage: undefined },
  WorkerFixtures
>({
  originalFixtureRepository: [
    async ({}, use) => {
      const directory = mkdtempSync(join(tmpdir(), 'burl-e2e-fixture-'));
      const repository = join(directory, 'fixture');
      execFileSync('bash', [join(repositoryRoot, 'scripts/make-fixture-repo.sh'), repository], {
        stdio: 'ignore',
      });
      await use(repository);
      removeDirectory(directory);
    },
    { scope: 'worker' },
  ],
  workDirectory: async ({}, use) => {
    const directory = mkdtempSync(join(tmpdir(), 'burl-e2e-'));
    writeFileSync(userGitConfig(directory), '');
    await use(directory);
    removeDirectory(directory);
  },
  fixtureRepository: async ({ workDirectory, originalFixtureRepository }, use) => {
    await use(copyFixtureRepository(originalFixtureRepository, workDirectory));
  },
  /** Fails a test whose page asked for something that the content security policy forbids, or left an error uncaught. */
  soundPage: [
    async ({ context }, use) => {
      const problems: string[] = [];
      context.on('console', (message) => {
        if (message.text().includes('Content Security Policy')) {
          problems.push(message.text());
        }
      });
      context.on('weberror', (webError) => {
        const { name, message, stack } = webError.error();
        // A page that is left while it still loads a part of itself gives that up.
        if (!message.includes('dynamically imported module')) {
          problems.push(stack === undefined || stack === '' ? `${name}: ${message}` : stack);
        }
      });
      await use(undefined);
      if (problems.length > 0) {
        throw new Error(problems.join('\n'));
      }
    },
    { auto: true },
  ],
  burlProcesses: async ({}, use) => {
    await use([]);
  },
  openBurl: async ({ page, workDirectory, burlProcesses }, use) => {
    await use(async (args, cwd) => {
      const burl = await startBurl(args, workDirectory, cwd);
      burlProcesses.push(burl.process);
      await page.goto(burl.startUrl);
      return page;
    });
    await closeRepositories(page);
    // Left first, so that it does not load a part of itself from a Burl that is ending.
    await page.goto('about:blank');
    await Promise.all(burlProcesses.map(stop));
  },
  restartBurl: async ({ page, workDirectory, burlProcesses }, use) => {
    await use(async (args, cwd) => {
      await page.goto('about:blank');
      await Promise.all(burlProcesses.map(stop));
      const burl = await startBurl(args, workDirectory, cwd);
      burlProcesses.push(burl.process);
      await page.goto(burl.startUrl);
      return page;
    });
  },
  gitDifftool: async ({ context, workDirectory }, use) => {
    const started: ChildProcess[] = [];
    await use(async (repository, path) => {
      const command = `'${executable.replaceAll('\\', '/')}' difftool "$LOCAL" "$REMOTE" "$MERGED" --print-start-url`;
      const git = spawn(
        'git',
        ['-c', `difftool.burl.cmd=${command}`, 'difftool', '--no-prompt', '--tool=burl', '--', path],
        { cwd: repository, env: burlEnvironment(workDirectory), stdio: ['ignore', 'pipe', 'inherit'] },
      );
      started.push(git);
      const exited = new Promise<number | null>((resolveExit) => {
        git.once('exit', resolveExit);
      });
      const page = await context.newPage();
      await page.goto(await printedStartUrl(git));
      return { page, exited };
    });
    await Promise.all(started.map(stop));
  },
  launchBurlAgain: async ({ workDirectory }, use) => {
    await use((args, cwd) => launchAgain(args, workDirectory, cwd));
  },
});

export { expect } from '@playwright/test';
