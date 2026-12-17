import { describe, expect, it, vi } from 'vitest';
import { EditBuffers, isDirty, type DiskVersion } from './editBuffers';

const repoId = 'r1';
const disk: DiskVersion = { text: 'one\n', hash: 'h1', encoding: 'utf-8', hasByteOrderMark: false };
const theirs: DiskVersion = { text: 'theirs\n', hash: 'h2', encoding: 'utf-8', hasByteOrderMark: false };

function opened() {
  const store = new EditBuffers();
  store.sync(repoId, 'a.txt', disk);
  return store;
}

describe('EditBuffers', () => {
  it('starts clean from a read and becomes dirty with an edit', () => {
    const store = opened();
    expect(isDirty(store.get(repoId, 'a.txt'))).toBe(false);

    store.edit(repoId, 'a.txt', 'two\n');

    expect(store.get(repoId, 'a.txt')?.text).toBe('two\n');
    expect([...store.dirtyPaths(repoId)]).toEqual(['a.txt']);
    store.edit(repoId, 'a.txt', 'one\n');
    expect(store.dirtyPaths(repoId).size).toBe(0);
  });

  it('bases a merged buffer on the newer disk version and keeps its text', () => {
    const store = opened();
    store.edit(repoId, 'a.txt', 'mine\n');
    store.sync(repoId, 'a.txt', theirs);

    store.edit(repoId, 'a.txt', 'theirs\nmine\n');
    store.rebaseOnDisk(repoId, 'a.txt');

    const buffer = store.get(repoId, 'a.txt');
    expect(buffer?.text).toBe('theirs\nmine\n');
    expect(buffer?.base).toEqual(theirs);
    expect(buffer?.changedOnDisk).toBeNull();
    expect(isDirty(buffer)).toBe(true);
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
