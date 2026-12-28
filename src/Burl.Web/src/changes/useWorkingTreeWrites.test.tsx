import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RepositoryStates } from '../app/repositoryStates';
import { RepositoryStatesContext } from '../app/repositoryStatesContext';
import { EditBuffers } from '../edit/editBuffers';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { useWorkingTreeWrites } from './useWorkingTreeWrites';

const discarded = { backupId: 'b1', paths: ['a.txt'], stillChanged: [] };

function setup(discard: Handler, takeSide: Handler = discard) {
  mockApi({ 'POST /api/repos/r1/discard': discard, 'POST /api/repos/r1/conflicts/take': takeSide });
  const client = new QueryClient();
  const states = new RepositoryStates();
  const buffers = new EditBuffers();
  buffers.sync('r1', 'a.txt', { text: 'one\n', hash: 'h1', encoding: 'utf-8', hasByteOrderMark: false });
  buffers.edit('r1', 'a.txt', 'unsaved\n');
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>
      <RepositoryStatesContext value={states}>
        <EditBuffersProvider store={buffers}>{children}</EditBuffersProvider>
      </RepositoryStatesContext>
    </QueryClientProvider>
  );
  const { result } = renderHook(() => useWorkingTreeWrites('r1'), { wrapper });
  return { result, buffers };
}

describe('useWorkingTreeWrites', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('drops the unsaved edits of discarded files and offers to undo', async () => {
    const { result, buffers } = setup(() => json(discarded));

    act(() => {
      result.current.discard(['a.txt']);
    });

    await waitFor(() => {
      expect(result.current.undoable).toEqual({ ...discarded, cause: 'Discard' });
    });
    expect(buffers.dirtyPaths('r1').size).toBe(0);
    expect(result.current.failure).toBeNull();
  });

  it('offers to undo taking one side of a conflict', async () => {
    const { result, buffers } = setup(() => json(discarded));

    act(() => {
      result.current.takeSide(['a.txt'], 'Head');
    });

    await waitFor(() => {
      expect(result.current.undoable).toEqual({ ...discarded, cause: 'TakeSide' });
    });
    expect(buffers.dirtyPaths('r1').size).toBe(0);
  });

  it('asks before it replaces files that are too large to copy', async () => {
    const bodies: unknown[] = [];
    const { result, buffers } = setup(async (request) => {
      const body = (await request.json()) as { withoutBackup: boolean };
      bodies.push(body);
      return body.withoutBackup
        ? json({ ...discarded, backupId: null })
        : problem(413, 'discard-too-large', 'Too large.', { totalBytes: 20, maxBytes: 10 });
    });

    act(() => {
      result.current.takeSide(['a.txt'], 'Incoming');
    });

    await waitFor(() => {
      expect(result.current.oversized).toEqual({
        paths: ['a.txt'],
        side: 'Incoming',
        totalBytes: 20,
        maxBytes: 10,
      });
    });
    expect(result.current.failure).toBeNull();
    expect(buffers.dirtyPaths('r1')).toEqual(new Set(['a.txt']));

    act(() => {
      result.current.takeSide(['a.txt'], 'Incoming', true);
    });

    await waitFor(() => {
      expect(buffers.dirtyPaths('r1').size).toBe(0);
    });
    expect(bodies).toEqual([
      { paths: ['a.txt'], side: 'Incoming', withoutBackup: false },
      { paths: ['a.txt'], side: 'Incoming', withoutBackup: true },
    ]);
    expect(result.current.undoable).toBeNull();
  });

  it('names the files that stay changed also when there is nothing to undo', async () => {
    const { result } = setup(() => json({ ...discarded, backupId: null, stillChanged: ['a.txt'] }));

    act(() => {
      result.current.discard(['a.txt'], true);
    });

    await waitFor(() => {
      expect(result.current.undoable?.stillChanged).toEqual(['a.txt']);
    });
    expect(result.current.undoable?.backupId).toBeNull();
  });

  it('does the same when only a hook failed, and shows its failure', async () => {
    const { result, buffers } = setup(() =>
      problem(422, 'checkout-hook-failed', 'The change was made.', { output: 'tool not found', discarded }),
    );

    act(() => {
      result.current.discard(['a.txt']);
    });

    await waitFor(() => {
      expect(result.current.failure?.error.message).toBe('The change was made.');
    });
    expect(result.current.undoable).toEqual({ ...discarded, cause: 'Discard' });
    expect(buffers.dirtyPaths('r1').size).toBe(0);
  });

  it('keeps the unsaved edits when nothing was discarded', async () => {
    const { result, buffers } = setup(() => problem(409, 'repository-locked', 'index.lock exists.'));

    act(() => {
      result.current.discard(['a.txt']);
    });

    await waitFor(() => {
      expect(result.current.failure?.error.message).toBe('index.lock exists.');
    });
    expect(result.current.undoable).toBeNull();
    expect(buffers.dirtyPaths('r1')).toEqual(new Set(['a.txt']));
  });
});
