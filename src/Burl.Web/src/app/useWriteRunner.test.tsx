import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/problem';
import { EditBuffers } from '../edit/editBuffers';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { answerLater } from '../test/answerLater';
import { RepositoryStates } from './repositoryStates';
import { RepositoryStatesContext } from './repositoryStatesContext';
import { useWriteRunner } from './useWriteRunner';

/** Writes that end when the test says so. */
function setup() {
  const started: string[] = [];
  const ends = new Map<string, (error?: Error) => void>();
  const client = new QueryClient();
  const states = new RepositoryStates();
  const buffers = new EditBuffers();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>
      <RepositoryStatesContext value={states}>
        <EditBuffersProvider store={buffers}>{children}</EditBuffersProvider>
      </RepositoryStatesContext>
    </QueryClientProvider>
  );
  const { result } = renderHook(() => useWriteRunner<'change'>('r1', 'changes'), { wrapper });
  const start = (name: string) => {
    act(() => {
      result.current.perform('change', () => {
        started.push(name);
        return new Promise<void>((resolve, reject) => {
          ends.set(name, (error) => {
            if (error === undefined) {
              resolve();
            } else {
              reject(error);
            }
          });
        });
      });
    });
  };
  const end = (name: string, error?: Error) =>
    act(async () => {
      ends.get(name)?.(error);
      await Promise.resolve();
    });
  return { result, started, start, end, buffers };
}

describe('useWriteRunner', () => {
  it('waits for a file of the repository that is being saved, also when the save fails', async () => {
    const { started, start, end, buffers } = setup();
    const { released, release } = answerLater();
    const save = buffers.save('r1', 'a.txt', async () => {
      await released;
      throw new Error('read-only');
    });
    start('stage');
    expect(started).toEqual([]);

    release();
    await act(async () => {
      await expect(save).rejects.toThrow('read-only');
    });

    expect(started).toEqual(['stage']);
    await end('stage');
  });

  it('does not wait for a save in another repository', () => {
    const { started, start, buffers } = setup();
    void buffers.save('r2', 'a.txt', () => new Promise(() => undefined));

    start('stage');

    expect(started).toEqual(['stage']);
  });

  it('runs a write started during another one after it', async () => {
    const { result, started, start, end } = setup();
    start('first');
    start('second');
    start('third');
    expect(started).toEqual(['first']);

    await end('first');
    expect(started).toEqual(['first', 'second']);
    expect(result.current.pending).toBe(true);
    await end('second');
    await end('third');

    expect(started).toEqual(['first', 'second', 'third']);
    expect(result.current.pending).toBe(false);
  });

  it('gives up the waiting writes when one fails and shows its failure', async () => {
    const { result, started, start, end } = setup();
    start('first');
    start('second');
    await end('first', new Error('no'));

    expect(started).toEqual(['first']);
    expect(result.current.pending).toBe(false);
    expect(result.current.failure?.error.message).toBe('no');

    start('third');
    expect(result.current.failure).toBeNull();
    await end('third');
    expect(started).toEqual(['first', 'third']);
  });

  it('runs a write refused for trust again', async () => {
    const { result, started, start, end } = setup();
    start('first');
    await end('first', new ApiError('POST /stage', 403, { type: 'https://burl/writes-not-allowed' }));
    expect(result.current.failure).toBeNull();

    act(() => {
      result.current.trustRequest?.retry();
    });
    expect(started).toEqual(['first', 'first']);
    await end('first');
    expect(result.current.pending).toBe(false);
  });
});
