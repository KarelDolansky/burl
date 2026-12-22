import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type GitHubRepository = components['schemas']['GitHubRepositoryInfo'];

/** The repository on github.com a remote points to; null when none does. */
export async function fetchGitHubRepository(repoId: string): Promise<GitHubRepository | null> {
  const response = unwrap(
    'GET /api/repos/{repoId}/github',
    await api.GET('/api/repos/{repoId}/github', { params: { path: { repoId } } }),
  );
  return response.repository;
}

/** Opens an https page on github.com in the default browser. */
export async function openWebPage(url: string): Promise<void> {
  ensureOk('POST /api/app/open-web-page', await api.POST('/api/app/open-web-page', { body: { url } }));
}

export type GitHubAccountStatus = components['schemas']['GitHubAccountStatus'];
export type GitHubSignInProgress = components['schemas']['GitHubSignInProgress'];

/** The github.com account Burl reads with; the token itself never reaches the UI. */
export async function fetchGitHubAccount(): Promise<GitHubAccountStatus> {
  return unwrap('GET /api/github/account', await api.GET('/api/github/account'));
}

/** Forgets Burl's sign-in and stops using the GitHub CLI's. */
export async function signOutOfGitHub(): Promise<void> {
  ensureOk('DELETE /api/github/account', await api.DELETE('/api/github/account'));
}

/** Uses the GitHub CLI's sign-in again whenever Burl has none of its own. */
export async function turnOnGitHubCliSignIn(): Promise<void> {
  ensureOk('PUT /api/github/account/cli-sign-in', await api.PUT('/api/github/account/cli-sign-in'));
}

/** Starts a device-flow sign-in; the user enters the returned code on the returned page. */
export async function startGitHubSignIn(): Promise<GitHubSignInProgress> {
  return unwrap('POST /api/github/sign-in', await api.POST('/api/github/sign-in'));
}

/** How far the running sign-in got. */
export async function fetchGitHubSignIn(): Promise<GitHubSignInProgress> {
  return unwrap('GET /api/github/sign-in', await api.GET('/api/github/sign-in'));
}

export async function cancelGitHubSignIn(): Promise<void> {
  ensureOk('DELETE /api/github/sign-in', await api.DELETE('/api/github/sign-in'));
}
