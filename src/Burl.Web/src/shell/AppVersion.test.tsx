import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { json, mockApi } from '../test/mockApi';
import { AppVersion } from './AppVersion';

function renderVersion(version: string) {
  mockApi({ 'GET /api/app/info': () => json({ version, canPickFolder: false, isOnWayland: false }) });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <AppVersion />
    </QueryClientProvider>,
  );
}

describe('AppVersion', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows the version and keeps the commit for the tooltip', async () => {
    renderVersion('1.2.3+0123456789abcdef0123456789abcdef01234567');

    const version = await screen.findByText('Burl 1.2.3');
    expect(version.title).toBe('Commit 0123456789abcdef0123456789abcdef01234567');
  });

  it('shows a build between two releases as it is', async () => {
    renderVersion('1.2.4-alpha.0.5');

    const version = await screen.findByText('Burl 1.2.4-alpha.0.5');
    expect(version.hasAttribute('title')).toBe(false);
  });
});
