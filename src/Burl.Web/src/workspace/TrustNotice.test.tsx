import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { queryKeys } from '../api/queryKeys';
import type { TrustInfo } from '../api/repositories';
import { json, mockApi, problem } from '../test/mockApi';
import { TrustNotice } from './TrustNotice';

const repoId = '00000000000000aa';

const restricted: TrustInfo = {
  isTrusted: false,
  isRestricted: true,
  commandSettings: [
    { key: 'core.fsmonitor', value: './watch.sh', origin: 'file:.git/config' },
    { key: 'filter.lfs.smudge', value: 'git-lfs smudge -- %f', origin: 'file:.git/config' },
  ],
  allowsWrites: false,
  writeCommandSettings: [],
};

function renderNotice(trust: TrustInfo, client = new QueryClient()) {
  return render(
    <QueryClientProvider client={client}>
      <TrustNotice repoId={repoId} trust={trust} />
    </QueryClientProvider>,
  );
}

describe('TrustNotice', () => {
  beforeEach(() => {
    sessionStorage.clear();
  });

  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows nothing when the repository is not restricted', () => {
    const { container } = renderNotice({
      isTrusted: false,
      isRestricted: false,
      commandSettings: [],
      allowsWrites: true,
      writeCommandSettings: [],
    });

    expect(container.innerHTML).toBe('');
  });

  it('lists every command setting with its origin', () => {
    renderNotice(restricted);

    const prompt = screen.getByRole('region', { name: 'Trust this repository?' });
    expect(prompt.textContent).toContain('core.fsmonitor = ./watch.sh');
    expect(prompt.textContent).toContain('filter.lfs.smudge = git-lfs smudge -- %f');
    expect(prompt.textContent).toContain('file:.git/config');
  });

  it('trusts the repository and refetches its data', async () => {
    const calls = mockApi({
      [`PUT /api/repos/${repoId}/trust`]: () =>
        json({ ...restricted, isTrusted: true, isRestricted: false, allowsWrites: true }),
    });
    const client = new QueryClient();
    const refetched = [queryKeys.status(repoId), queryKeys.repositories];
    for (const key of refetched) {
      client.setQueryData(key, {});
    }
    renderNotice(restricted, client);

    fireEvent.click(screen.getByRole('button', { name: 'Trust repository' }));

    await waitFor(() => {
      expect(refetched.map((key) => client.getQueryState(key)?.isInvalidated)).toEqual([true, true]);
    });
    expect(calls).toEqual([`PUT /api/repos/${repoId}/trust`]);
  });

  it('shows why trusting failed', async () => {
    mockApi({
      [`PUT /api/repos/${repoId}/trust`]: () =>
        problem(500, 'settings-not-saved', 'The settings file is read-only.'),
    });
    renderNotice(restricted);

    fireEvent.click(screen.getByRole('button', { name: 'Trust repository' }));

    expect((await screen.findByRole('alert')).textContent).toContain('The settings file is read-only.');
  });

  it('keeps the repository restricted with a banner for the rest of the session', () => {
    const first = renderNotice(restricted);

    fireEvent.click(screen.getByRole('button', { name: 'Keep restricted' }));

    expect(screen.queryByRole('region', { name: 'Trust this repository?' })).toBeNull();
    expect(screen.getByRole('status').textContent).toContain('Restricted mode');

    first.unmount();
    renderNotice(restricted);
    expect(screen.getByRole('status').textContent).toContain('Restricted mode');

    fireEvent.click(screen.getByRole('button', { name: 'Review…' }));
    screen.getByRole('region', { name: 'Trust this repository?' });
  });
});
