import { afterEach, describe, expect, it, vi } from 'vitest';
import { answerLater } from '../test/answerLater';
import { json, mockApi, problem } from '../test/mockApi';
import { EditBuffers, isDirty } from './editBuffers';
import { saveBuffer } from './saveBuffer';

const repoId = '00000000000000aa';
const url = `PUT /api/repos/${repoId}/file`;

function opened() {
  const store = new EditBuffers();
  store.sync(repoId, 'a.txt', { text: 'one\n', hash: 'h1', encoding: 'utf-8', hasByteOrderMark: false });
  return store;
}

describe('saveBuffer', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('saves again what was typed during a save, over the version that save wrote', async () => {
    const store = opened();
    const { released, release } = answerLater();
    const sent: { content: string; baseHash: string }[] = [];
    mockApi({
      [url]: async (request) => {
        const body = (await request.json()) as { content: string; baseHash: string };
        sent.push({ content: body.content, baseHash: body.baseHash });
        await released;
        return json({ contentHash: `h${String(sent.length + 1)}`, size: 1 });
      },
    });
    store.edit(repoId, 'a.txt', 'two\n');
    const first = saveBuffer(store, repoId, 'a.txt');
    await vi.waitFor(() => {
      expect(sent).toHaveLength(1);
    });
    store.edit(repoId, 'a.txt', 'three\n');
    const second = saveBuffer(store, repoId, 'a.txt');
    release();

    expect(await Promise.all([first, second])).toEqual(['saved', 'saved']);
    expect(sent).toEqual([
      { content: 'two\n', baseHash: 'h1' },
      { content: 'three\n', baseHash: 'h2' },
    ]);
    expect(isDirty(store.get(repoId, 'a.txt'))).toBe(false);
  });

  it('leaves the edit unsaved when the file changed on disk', async () => {
    const store = opened();
    mockApi({ [url]: () => problem(409, 'file-changed-on-disk', 'changed') });
    store.edit(repoId, 'a.txt', 'two\n');

    expect(await saveBuffer(store, repoId, 'a.txt')).toBe('changed-on-disk');

    expect(isDirty(store.get(repoId, 'a.txt'))).toBe(true);
    expect(store.isSaving(repoId, 'a.txt')).toBe(false);
  });
});
