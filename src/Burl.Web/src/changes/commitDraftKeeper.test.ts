import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { CommitDraft } from '../api/commitDraft';
import { RepositoryState } from '../app/repositoryStates';
import { json, mockApi, problem } from '../test/mockApi';
import { CommitDraftKeeper, commitDraftOf } from './commitDraftKeeper';

const url = '/api/repos/r1/commit-draft';
const none: CommitDraft = { message: null, amendment: null };

describe('CommitDraftKeeper', () => {
  let saves: CommitDraft[];
  let stored: CommitDraft;
  let answer: () => Promise<Response>;

  beforeEach(() => {
    vi.useFakeTimers();
    sessionStorage.clear();
    saves = [];
    stored = none;
    answer = () => Promise.resolve(new Response(null, { status: 204 }));
    mockApi({
      [`GET ${url}`]: () => json(stored),
      [`PUT ${url}`]: async (request) => {
        saves.push((await request.json()) as CommitDraft);
        return answer();
      },
    });
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('shows what was saved before the page and does not save it again', async () => {
    stored = { message: 'Earlier', amendment: null };
    const keeper = new CommitDraftKeeper('r1');
    expect(keeper.isLoaded()).toBe(false);

    await keeper.load();
    await keeper.save();

    expect(keeper.isLoaded()).toBe(true);
    expect(keeper.get()).toEqual(stored);
    expect(saves).toEqual([]);
  });

  it('keeps what is written while the saved message is read', async () => {
    stored = { message: 'Earlier', amendment: null };
    const keeper = new CommitDraftKeeper('r1');
    const loading = keeper.load();
    keeper.change({ message: 'New' });

    await loading;

    expect(keeper.get().message).toBe('New');
  });

  it('does not replace a saved message that cannot be read', async () => {
    let status = 500;
    stored = { message: 'Earlier', amendment: null };
    mockApi({
      [`GET ${url}`]: () => json(status === 200 ? stored : { title: 'Failed' }, status),
      [`PUT ${url}`]: async (request) => {
        saves.push((await request.json()) as CommitDraft);
        return answer();
      },
    });
    const keeper = new CommitDraftKeeper('r1');
    await keeper.load();
    expect(keeper.isLoaded()).toBe(false);
    expect(keeper.getFailure()?.kind).toBe('read');

    const reloaded = new CommitDraftKeeper('r1');
    await vi.advanceTimersByTimeAsync(1000);
    expect(reloaded.isLoaded()).toBe(false);
    expect(saves).toEqual([]);

    status = 200;
    await keeper.load();
    expect(keeper.get()).toEqual(stored);
    expect(keeper.getFailure()).toBeNull();
  });

  it('begins a new message instead of one that cannot be read when the user wants it', async () => {
    mockApi({ [`GET ${url}`]: () => json({ title: 'Failed' }, 500) });
    const keeper = new CommitDraftKeeper('r1');
    await keeper.load();

    keeper.startNew();

    expect(keeper.isLoaded()).toBe(true);
    expect(keeper.get()).toEqual(none);
    expect(keeper.getFailure()).toBeNull();
  });

  it('reads a message again after a reload when nothing is unsaved', async () => {
    const keeper = new CommitDraftKeeper('r1');
    keeper.change({ message: 'Typed' });
    await vi.advanceTimersByTimeAsync(300);
    stored = none;

    const reloaded = new CommitDraftKeeper('r1');
    await reloaded.load();
    await vi.advanceTimersByTimeAsync(1000);

    expect(reloaded.get()).toEqual(none);
    expect(saves).toEqual([{ message: 'Typed', amendment: null }]);
  });

  it('saves once after several changes, and an empty message at once', async () => {
    const keeper = new CommitDraftKeeper('r1');
    keeper.change({ message: 'a' });
    keeper.change({ message: 'ab' });
    await vi.advanceTimersByTimeAsync(299);
    expect(saves).toEqual([]);
    await vi.advanceTimersByTimeAsync(1);
    expect(saves).toEqual([{ message: 'ab', amendment: null }]);

    keeper.change({ message: null });
    await vi.advanceTimersByTimeAsync(0);

    expect(saves.at(-1)).toEqual(none);
    await vi.advanceTimersByTimeAsync(1000);
    expect(saves).toHaveLength(2);
  });

  it('saves one after the other, and the last one wins', async () => {
    const ends: (() => void)[] = [];
    answer = () =>
      new Promise((resolve) => {
        ends.push(() => {
          resolve(new Response(null, { status: 204 }));
        });
      });
    const keeper = new CommitDraftKeeper('r1');
    keeper.change({ message: 'a' });
    await vi.advanceTimersByTimeAsync(300);
    keeper.change({ message: 'ab' });
    await vi.advanceTimersByTimeAsync(300);
    keeper.change({ message: 'abc' });
    await vi.advanceTimersByTimeAsync(300);
    expect(saves.map((draft) => draft.message)).toEqual(['a']);

    ends[0]?.();
    await vi.advanceTimersByTimeAsync(0);

    expect(saves.map((draft) => draft.message)).toEqual(['a', 'abc']);
    ends[1]?.();
    await keeper.save();
    expect(saves).toHaveLength(2);
  });

  it('tries a failed save again with the next change', async () => {
    answer = () => Promise.resolve(json({ title: 'Failed' }, 500));
    const keeper = new CommitDraftKeeper('r1');
    keeper.change({ message: 'a' });
    await keeper.save();
    expect(keeper.getFailure()?.kind).toBe('save');
    answer = () => Promise.resolve(new Response(null, { status: 204 }));

    keeper.change({ amendment: { commit: 'c1', fills: false, message: null } });
    await vi.advanceTimersByTimeAsync(300);

    expect(saves.at(-1)).toEqual({ message: 'a', amendment: { commit: 'c1', fills: false, message: null } });
    expect(keeper.getFailure()).toBeNull();
  });

  it('keeps an unsaved change when the page is loaded again, and saves it', async () => {
    new CommitDraftKeeper('r1').change({ message: 'Typed' });
    vi.clearAllTimers();

    const reloaded = new CommitDraftKeeper('r1');

    expect(reloaded.isLoaded()).toBe(true);
    expect(reloaded.get().message).toBe('Typed');
    await vi.advanceTimersByTimeAsync(300);
    expect(saves).toEqual([{ message: 'Typed', amendment: null }]);
  });

  it('does not let its repository close with a message that cannot be saved', async () => {
    answer = () => Promise.resolve(problem(500, 'file-access-failed', 'The disk is full.'));
    const keeper = new CommitDraftKeeper('r1');
    keeper.change({ message: 'Half a message' });

    await expect(keeper.saveToClose()).rejects.toThrow('The disk is full.');
    expect(keeper.get().message).toBe('Half a message');

    keeper.change({ message: null });
    await keeper.saveToClose();
    keeper.change({ message: 'Another one' });
    answer = () => Promise.resolve(new Response(null, { status: 204 }));
    await keeper.saveToClose();
    expect(saves.at(-1)?.message).toBe('Another one');
  });

  it('is one per state of a repository', () => {
    const state = new RepositoryState();
    expect(commitDraftOf(state, 'r1')).toBe(commitDraftOf(state, 'r1'));
    expect(commitDraftOf(new RepositoryState(), 'r1')).not.toBe(commitDraftOf(state, 'r1'));
  });
});
