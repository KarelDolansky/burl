import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { CommitSummary, GitRef } from '../api/history';
import { answerLater } from '../test/answerLater';
import { json, mockApi, problem } from '../test/mockApi';
import { RevisionPicker, type ChosenRevision } from './RevisionPicker';
import { testTip } from '../test/refs';

const repoId = '00000000000000aa';
const main = 'a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1';
const topic = 'b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2';
const tagged = 'c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3';

const refs: GitRef[] = [
  { kind: 'Branch', name: 'main', fullName: 'refs/heads/main', commit: main, isHead: true, tip: testTip },
  {
    kind: 'Branch',
    name: 'feature/login',
    fullName: 'refs/heads/feature/login',
    commit: topic,
    isHead: false,
    tip: testTip,
  },
  {
    kind: 'RemoteBranch',
    name: 'origin/main',
    fullName: 'refs/remotes/origin/main',
    commit: main,
    isHead: false,
    tip: testTip,
  },
  { kind: 'Tag', name: 'v1.0', fullName: 'refs/tags/v1.0', commit: tagged, isHead: false, tip: testTip },
];

const commits: CommitSummary[] = [
  {
    id: topic,
    parents: [main],
    authorName: 'Alice Example',
    authorEmail: 'alice@example.com',
    authorDate: '2024-01-15T09:01:00Z',
    subject: 'Validate the login form',
  },
];

function renderPicker(onChoose: (revision: ChosenRevision) => void, onClose = vi.fn()) {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RevisionPicker repoId={repoId} path="src/login.ts" onChoose={onChoose} onClose={onClose} />
    </QueryClientProvider>,
  );
}

function mockHistory(extra: Parameters<typeof mockApi>[0] = {}) {
  return mockApi({
    [`GET /api/repos/${repoId}/refs`]: () => json({ refs, unreadable: [] }),
    [`GET /api/repos/${repoId}/log`]: (_request, url) =>
      url.searchParams.has('ref') ? json({ commits: [], hasMore: false }) : json({ commits, hasMore: false }),
    ...extra,
  });
}

describe('RevisionPicker', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('chooses a branch with the keyboard', async () => {
    const calls = mockHistory();
    const onChoose = vi.fn();
    renderPicker(onChoose);
    const input = screen.getByRole('combobox', { name: 'Branch, tag, commit or revision' });
    await screen.findByRole('option', { name: /feature\/login/ });

    expect(document.activeElement).toBe(input);
    fireEvent.keyDown(input, { key: 'ArrowDown' });
    fireEvent.keyDown(input, { key: 'Enter' });

    expect(onChoose).toHaveBeenCalledWith({
      commit: topic,
      label: 'feature/login',
      revision: 'feature/login',
    });
    expect(calls).toContain(`GET /api/repos/${repoId}/log?path=src%2Flogin.ts&take=50`);
  });

  it('chooses a recent commit by its short id', async () => {
    mockHistory();
    const onChoose = vi.fn();
    renderPicker(onChoose);

    fireEvent.click(await screen.findByRole('option', { name: /Validate the login form/ }));

    expect(onChoose).toHaveBeenCalledWith({ commit: topic, label: 'b2b2b2b', revision: topic });
  });

  it('resolves a typed revision and keeps it as the label', async () => {
    const calls = mockHistory({
      [`GET /api/repos/${repoId}/log`]: (_request, url) =>
        url.searchParams.get('ref') === 'HEAD~1'
          ? json({ commits: [{ ...commits[0], id: tagged }], hasMore: true })
          : json({ commits, hasMore: false }),
    });
    const onChoose = vi.fn();
    renderPicker(onChoose);
    const input = screen.getByRole('combobox');
    await screen.findByRole('option', { name: /^origin\/main/ });

    fireEvent.change(input, { target: { value: 'HEAD~1' } });
    fireEvent.keyDown(input, { key: 'Enter' });

    await waitFor(() => {
      expect(onChoose).toHaveBeenCalledWith({ commit: tagged, label: 'HEAD~1', revision: 'HEAD~1' });
    });
    expect(calls).toContain(`GET /api/repos/${repoId}/log?ref=HEAD~1&take=1`);
  });

  it('shows why a typed revision cannot be used', async () => {
    mockHistory({
      [`GET /api/repos/${repoId}/log`]: (_request, url) =>
        url.searchParams.has('ref')
          ? problem(404, 'revision-not-found', "'nope' does not name a commit.")
          : json({ commits, hasMore: false }),
    });
    const onChoose = vi.fn();
    renderPicker(onChoose);
    const input = screen.getByRole('combobox');
    await screen.findByRole('option', { name: /^origin\/main/ });

    fireEvent.change(input, { target: { value: 'nope' } });
    fireEvent.keyDown(input, { key: 'Enter' });

    expect((await screen.findByRole('alert')).textContent).toContain("'nope' does not name a commit.");
    expect(onChoose).not.toHaveBeenCalled();
  });

  it('closes on Escape and on a click outside the dialog', async () => {
    mockHistory();
    const onClose = vi.fn();
    renderPicker(vi.fn(), onClose);
    const dialog = screen.getByRole('dialog', { name: 'Compare src/login.ts with branch or revision' });
    await screen.findByRole('option', { name: /^origin\/main/ });

    fireEvent.keyDown(screen.getByRole('combobox'), { key: 'Escape' });
    const overlay = dialog.parentElement;
    expect(overlay).not.toBeNull();
    if (overlay !== null) {
      fireEvent.mouseDown(overlay);
    }

    expect(onClose).toHaveBeenCalledTimes(2);
  });

  describe('while an expression is resolved', () => {
    async function resolveSlowly() {
      const answered = answerLater();
      const asked: string[] = [];
      mockHistory({
        [`GET /api/repos/${repoId}/log`]: async (_request, url) => {
          const ref = url.searchParams.get('ref');
          if (ref === null) {
            return json({ commits, hasMore: false });
          }
          asked.push(ref);
          if (ref === 'HEAD~1') {
            await answered.released;
          }
          return json({ commits, hasMore: false });
        },
      });
      const onChoose = vi.fn();
      const view = renderPicker(onChoose);
      const input = screen.getByRole('combobox', { name: 'Branch, tag, commit or revision' });
      await screen.findByRole('option', { name: /feature\/login/ });
      const choose = async (expression: string) => {
        fireEvent.change(input, { target: { value: expression } });
        fireEvent.keyDown(input, { key: 'Enter' });
        await waitFor(() => {
          expect(asked).toContain(expression);
        });
      };
      await choose('HEAD~1');
      const answer = async () => {
        answered.release();
        await new Promise((resolve) => setTimeout(resolve, 20));
      };
      return { view, onChoose, choose, answer };
    }

    it('chooses nothing after it was closed', async () => {
      const { view, onChoose, answer } = await resolveSlowly();

      view.unmount();
      await answer();

      expect(onChoose).not.toHaveBeenCalled();
    });

    it('chooses only what was typed last', async () => {
      const { onChoose, choose, answer } = await resolveSlowly();

      await choose('HEAD~2');
      await waitFor(() => {
        expect(onChoose).toHaveBeenCalledTimes(1);
      });
      await answer();

      expect(onChoose.mock.calls).toEqual([[{ commit: topic, label: 'HEAD~2', revision: 'HEAD~2' }]]);
    });
  });
});
