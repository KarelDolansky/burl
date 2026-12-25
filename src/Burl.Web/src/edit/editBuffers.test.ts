import { describe, expect, it, vi } from 'vitest';
import { answerLater } from '../test/answerLater';
import { EditBuffers, isDirty, sameContent, type DiskVersion } from './editBuffers';

const repoId = 'r1';
const disk: DiskVersion = { text: 'one\n', hash: 'h1', encoding: 'utf-8', hasByteOrderMark: false };
const theirs: DiskVersion = { text: 'theirs\n', hash: 'h2', encoding: 'utf-8', hasByteOrderMark: false };

function opened() {
  const store = new EditBuffers();
  store.sync(repoId, 'a.txt', disk);
  return store;
}

describe('EditBuffers', () => {
  it('does not count joined line breaks of a file with mixed line breaks as an edit', () => {
    const mixed: DiskVersion = { ...disk, text: 'one\r\ntwo\nthree\r\n', hash: 'h3' };
    const newer: DiskVersion = { ...disk, text: 'one\r\nTWO\r\nthree\r\n', hash: 'h4' };
    const store = new EditBuffers();
    store.sync(repoId, 'a.cs', mixed);

    store.edit(repoId, 'a.cs', 'one\r\ntwo\r\nthree\r\n');
    expect(store.dirtyPaths(repoId).size).toBe(0);

    store.sync(repoId, 'a.cs', newer);
    expect(store.get(repoId, 'a.cs')?.text).toBe(newer.text);
    expect(store.get(repoId, 'a.cs')?.changedOnDisk).toBeNull();
  });

  it('compares texts apart from their line breaks', () => {
    expect(sameContent('a\r\nb\rc\n', 'a\nb\nc\n')).toBe(true);
    expect(sameContent('a\r\nb\n', 'a\nb \n')).toBe(false);
    expect(sameContent('a\n', 'a')).toBe(false);
  });

  it('starts clean from a read and becomes dirty with an edit', () => {
    const store = opened();
    expect(isDirty(store.get(repoId, 'a.txt'))).toBe(false);

    store.edit(repoId, 'a.txt', 'two\n');

    expect(store.get(repoId, 'a.txt')?.text).toBe('two\n');
    expect([...store.dirtyPaths(repoId)]).toEqual(['a.txt']);
    store.edit(repoId, 'a.txt', 'one\n');
    expect(store.dirtyPaths(repoId).size).toBe(0);
  });

  it('takes a version written to disk over the edit', () => {
    const store = opened();
    store.edit(repoId, 'a.txt', 'mine\n');
    store.sync(repoId, 'a.txt', theirs);
    const merged = { ...theirs, text: 'theirs\nmine\n', hash: 'merged' };

    store.replace(repoId, 'a.txt', merged);

    const buffer = store.get(repoId, 'a.txt');
    expect(buffer?.text).toBe('theirs\nmine\n');
    expect(buffer?.base).toEqual(merged);
    expect(buffer?.changedOnDisk).toBeNull();
    expect(isDirty(buffer)).toBe(false);
    expect(store.dirtyPaths(repoId).size).toBe(0);
  });

  it('follows the disk while clean and keeps a newer disk version aside while dirty', () => {
    const store = opened();
    store.sync(repoId, 'a.txt', theirs);
    expect(store.get(repoId, 'a.txt')?.text).toBe('theirs\n');

    store.edit(repoId, 'a.txt', 'mine\n');
    store.sync(repoId, 'a.txt', disk);

    const buffer = store.get(repoId, 'a.txt');
    expect(buffer?.text).toBe('mine\n');
    expect(buffer?.base).toEqual(theirs);
    expect(buffer?.changedOnDisk).toEqual(disk);
  });

  it('has nothing unsaved once another program saved the same text', () => {
    const store = opened();
    store.edit(repoId, 'a.txt', 'mine\n');
    store.sync(repoId, 'a.txt', theirs);

    store.sync(repoId, 'a.txt', { ...theirs, text: 'mine\n', hash: 'h3' });

    const buffer = store.get(repoId, 'a.txt');
    expect(isDirty(buffer)).toBe(false);
    expect(buffer?.changedOnDisk).toBeNull();
    expect(buffer?.base.hash).toBe('h3');
    expect(store.dirtyPaths(repoId).size).toBe(0);
  });

  it('takes a new decoding of the same bytes without touching unsaved text', () => {
    const store = opened();
    store.edit(repoId, 'a.txt', 'mine\n');

    store.sync(repoId, 'a.txt', { ...disk, encoding: 'windows-1250' });

    const buffer = store.get(repoId, 'a.txt');
    expect(buffer?.text).toBe('mine\n');
    expect(buffer?.base.encoding).toBe('windows-1250');
    expect(buffer?.changedOnDisk).toBeNull();
  });

  it('reloads the version that changed on disk', () => {
    const store = opened();
    store.edit(repoId, 'a.txt', 'mine\n');
    store.sync(repoId, 'a.txt', theirs);

    store.reload(repoId, 'a.txt');

    const buffer = store.get(repoId, 'a.txt');
    expect(buffer?.text).toBe('theirs\n');
    expect(isDirty(buffer)).toBe(false);
    expect(buffer?.changedOnDisk).toBeNull();
  });

  it('records a save and keeps edits made while saving', () => {
    const store = opened();
    store.edit(repoId, 'a.txt', 'saved\n');
    store.edit(repoId, 'a.txt', 'saved and more\n');

    store.saved(repoId, 'a.txt', 'saved\n', 'h3');

    const buffer = store.get(repoId, 'a.txt');
    expect(buffer?.base.hash).toBe('h3');
    expect(buffer?.base.text).toBe('saved\n');
    expect(isDirty(buffer)).toBe(true);
  });

  it('ignores a read that was asked for before the save', () => {
    const store = opened();
    const before = performance.now();
    store.edit(repoId, 'a.txt', 'saved\n');
    store.saved(repoId, 'a.txt', 'saved\n', 'h3');

    store.sync(repoId, 'a.txt', disk, before);
    expect(store.get(repoId, 'a.txt')?.text).toBe('saved\n');

    store.edit(repoId, 'a.txt', 'saved and more\n');
    store.sync(repoId, 'a.txt', disk, before);
    expect(store.get(repoId, 'a.txt')?.text).toBe('saved and more\n');
    expect(store.get(repoId, 'a.txt')?.changedOnDisk).toBeNull();

    store.sync(repoId, 'a.txt', disk, performance.now() + 1);
    expect(store.get(repoId, 'a.txt')?.changedOnDisk).toEqual(disk);
  });

  it('keeps a saved buffer after its view closed until the file is read again', () => {
    const store = opened();
    store.edit(repoId, 'a.txt', 'saved\n');
    store.saved(repoId, 'a.txt', 'saved\n', 'h3');

    store.release(repoId, 'a.txt');
    expect(store.get(repoId, 'a.txt')?.text).toBe('saved\n');

    store.sync(repoId, 'a.txt', { ...disk, text: 'saved\n', hash: 'h3' }, performance.now() + 1);
    store.release(repoId, 'a.txt');
    expect(store.get(repoId, 'a.txt')).toBeUndefined();
  });

  it('asks about unsaved changes after the running saves, but not later than in a second', async () => {
    vi.useFakeTimers();
    try {
      const store = opened();
      const ask = vi.fn();
      store.afterSaves(ask);
      expect(ask).toHaveBeenCalledTimes(1);

      const { released, release } = answerLater();
      const save = store.save(repoId, 'a.txt', () => released);
      expect(store.isSaving(repoId, 'a.txt')).toBe(true);
      store.afterSaves(ask, 'r2');
      expect(ask).toHaveBeenCalledTimes(2);
      store.afterSaves(ask, repoId);
      expect(ask).toHaveBeenCalledTimes(2);
      release();
      await save;
      await vi.advanceTimersByTimeAsync(0);
      expect(store.isSaving(repoId, 'a.txt')).toBe(false);
      expect(ask).toHaveBeenCalledTimes(3);

      void store.save(repoId, 'a.txt', () => new Promise(() => undefined));
      store.afterSaves(ask);
      await vi.advanceTimersByTimeAsync(900);
      expect(ask).toHaveBeenCalledTimes(3);
      await vi.advanceTimersByTimeAsync(200);
      expect(ask).toHaveBeenCalledTimes(4);
    } finally {
      vi.useRealTimers();
    }
  });

  it('releases only clean buffers and forgets a closed repository', () => {
    const store = opened();
    store.sync(repoId, 'b.txt', disk);
    store.edit(repoId, 'b.txt', 'mine\n');

    store.release(repoId, 'a.txt');
    store.release(repoId, 'b.txt');

    expect(store.get(repoId, 'a.txt')).toBeUndefined();
    expect(store.get(repoId, 'b.txt')).toBeDefined();
    store.forget(repoId);
    expect(store.get(repoId, 'b.txt')).toBeUndefined();
    expect(store.dirtyPaths(repoId).size).toBe(0);
  });

  it('discards a buffer with its unsaved changes', () => {
    const store = opened();
    store.edit(repoId, 'a.txt', 'mine\n');

    store.discard(repoId, 'a.txt');

    expect(store.get(repoId, 'a.txt')).toBeUndefined();
    expect(store.dirtyPaths(repoId).size).toBe(0);
  });

  it('notifies only on changes and keeps snapshots stable', () => {
    const store = opened();
    const listener = vi.fn();
    store.subscribe(listener);
    const before = store.get(repoId, 'a.txt');
    const paths = store.dirtyPaths(repoId);

    store.sync(repoId, 'a.txt', { ...disk });
    store.edit(repoId, 'a.txt', 'one\n');

    expect(listener).not.toHaveBeenCalled();
    expect(store.get(repoId, 'a.txt')).toBe(before);
    expect(store.dirtyPaths(repoId)).toBe(paths);
  });
});
