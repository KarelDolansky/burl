import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { GitHubAccountStatus, GitHubSignInProgress } from '../api/github';
import { queryKeys } from '../api/queryKeys';
import { removeClipboard, stubClipboard } from '../test/clipboard';
import { json, mockApi, problem } from '../test/mockApi';
import { GitHubSettings } from './GitHubSettings';

const signedOut: GitHubAccountStatus = {
  enabled: true,
  login: null,
  source: null,
  canSignIn: true,
  remembersSignIn: true,
  cliInstalled: true,
  usesCliSignIn: true,
  storeProblem: null,
};

function progress(
  state: GitHubSignInProgress['state'],
  problemText: string | null = null,
): GitHubSignInProgress {
  return {
    state,
    userCode: 'WDJB-MJHT',
    verificationUri: 'https://github.com/login/device',
    expiresAt: '2026-03-02T09:15:00Z',
    problem: problemText,
  };
}

function renderSettings(): QueryClient {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <GitHubSettings />
    </QueryClientProvider>,
  );
  return client;
}

describe('GitHub settings', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
    removeClipboard();
  });

  it('forgets what the account could see when it signs out', async () => {
    let account: GitHubAccountStatus = { ...signedOut, login: 'alice-example', source: 'Cli' };
    mockApi({
      'GET /api/github/account': () => json(account),
      'DELETE /api/github/account': () => {
        account = { ...signedOut, usesCliSignIn: false };
        return new Response(null, { status: 204 });
      },
    });
    const client = renderSettings();
    const key = queryKeys.gitHubPullRequests('r1');
    client.setQueryData(key, { pullRequests: [], total: 0 });

    fireEvent.click(await screen.findByRole('button', { name: 'Sign out' }));

    await screen.findByRole('button', { name: 'Use the GitHub CLI sign-in' });
    expect(client.getQueryData(key)).toBeUndefined();
  });

  it('signs out of the GitHub CLI sign-in and can use it again', async () => {
    let account: GitHubAccountStatus = { ...signedOut, login: 'alice-example', source: 'Cli' };
    const calls = mockApi({
      'GET /api/github/account': () => json(account),
      'DELETE /api/github/account': () => {
        account = { ...signedOut, usesCliSignIn: false };
        return new Response(null, { status: 204 });
      },
      'PUT /api/github/account/cli-sign-in': () => {
        account = { ...signedOut, login: 'alice-example', source: 'Cli' };
        return new Response(null, { status: 204 });
      },
    });
    renderSettings();

    expect(await screen.findByText(/through the GitHub CLI/)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Sign out' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Use the GitHub CLI sign-in' }));

    expect(await screen.findByText('alice-example')).toBeTruthy();
    expect(calls).toContain('DELETE /api/github/account');
    expect(calls).toContain('PUT /api/github/account/cli-sign-in');
  });

  it('shows the code to enter on GitHub until the sign-in succeeds', async () => {
    const clipboard = stubClipboard();
    let account = signedOut;
    let answers: GitHubSignInProgress[] = [progress('Waiting')];
    const opened: string[] = [];
    mockApi({
      'GET /api/github/account': () => json(account),
      'POST /api/github/sign-in': () => json(progress('Waiting')),
      'GET /api/github/sign-in': () => json(answers.shift() ?? progress('SignedIn')),
      'POST /api/app/open-web-page': async (request) => {
        opened.push(((await request.json()) as { url: string }).url);
        return new Response(null, { status: 204 });
      },
    });
    renderSettings();

    fireEvent.click(await screen.findByRole('button', { name: 'Sign in to GitHub' }));

    expect((await screen.findByLabelText('Sign-in code')).textContent).toBe('WDJB-MJHT');
    fireEvent.click(screen.getByRole('button', { name: 'Copy the code' }));
    fireEvent.click(screen.getByRole('button', { name: 'Open GitHub' }));
    await vi.waitFor(() => {
      expect(opened).toEqual(['https://github.com/login/device']);
    });
    expect(clipboard.writeText).toHaveBeenCalledWith('WDJB-MJHT');

    account = { ...signedOut, login: 'alice-example', source: 'Burl' };
    answers = [];
    expect(await screen.findByText('alice-example', {}, { timeout: 5000 })).toBeTruthy();
    expect(screen.queryByLabelText('Sign-in code')).toBeNull();
  });

  it('explains a sign-in that was declined', async () => {
    mockApi({
      'GET /api/github/account': () => json(signedOut),
      'POST /api/github/sign-in': () => json(progress('Waiting')),
      'GET /api/github/sign-in': () => json(progress('Denied', 'The sign-in was declined on GitHub.')),
      'DELETE /api/github/sign-in': () => new Response(null, { status: 204 }),
    });
    renderSettings();

    fireEvent.click(await screen.findByRole('button', { name: 'Sign in to GitHub' }));

    expect(await screen.findByText('The sign-in was declined on GitHub.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Back' }));
    expect(await screen.findByRole('button', { name: 'Sign in to GitHub' })).toBeTruthy();
  });

  it('points to the GitHub CLI when Burl cannot sign in on its own', async () => {
    mockApi({ 'GET /api/github/account': () => json({ ...signedOut, canSignIn: false }) });
    renderSettings();

    expect(
      await screen.findByText('Sign in with the GitHub CLI (gh auth login), then check again.'),
    ).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Sign in to GitHub' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Check again' })).toBeTruthy();
  });

  it('says when a sign-in lasts only until Burl closes', async () => {
    mockApi({
      'GET /api/github/account': () =>
        json({
          ...signedOut,
          login: 'alice-example',
          source: 'Burl',
          remembersSignIn: false,
          storeProblem: 'The keyring is locked.',
        }),
    });
    renderSettings();

    expect(
      await screen.findByText('The sign-in lasts until Burl closes: The keyring is locked.'),
    ).toBeTruthy();
  });

  it('says when GitHub access is turned off', async () => {
    mockApi({ 'GET /api/github/account': () => json({ ...signedOut, enabled: false }) });
    renderSettings();

    expect(await screen.findByText('GitHub access is turned off in the configuration.')).toBeTruthy();
  });

  it('shows why GitHub cannot be reached', async () => {
    mockApi({
      'GET /api/github/account': () => problem(502, 'github-unreachable', 'GitHub cannot be reached.'),
    });
    renderSettings();

    expect(await screen.findByText('GitHub cannot be reached.')).toBeTruthy();
  });
});
