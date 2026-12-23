import { describe, expect, it } from 'vitest';
import {
  changeRow,
  editProblem,
  editRows,
  editSteps,
  hasNewMessage,
  moveRow,
  resultingMessage,
  squashTarget,
} from './historyEdit';

const commit = (id: string, message: string) => ({
  id: id.repeat(40),
  message,
  authorName: 'Alice Example',
  authorDate: '2026-01-01T00:00:00Z',
});

const commits = [commit('c', 'Third'), commit('b', 'Second\n\nBody'), commit('a', 'First')];
const rows = editRows(commits);

describe('editing the history', () => {
  it('needs a change', () => {
    expect(editProblem(rows, commits)).toBe('Nothing is changed yet.');
    expect(editProblem(changeRow(rows, 0, { message: 'Third\n' }), commits)).toBe('Nothing is changed yet.');
    expect(editProblem(changeRow(rows, 0, { message: 'Other' }), commits)).toBeNull();
  });

  it('gives the steps oldest first in the new order', () => {
    expect(editSteps(moveRow(rows, 0, 1)).map((step) => step.commit[0])).toEqual(['a', 'c', 'b']);
    expect(editProblem(moveRow(rows, 0, 1), commits)).toBeNull();
    expect(moveRow(rows, 0, -1)).toBe(rows);
    expect(moveRow(rows, 2, 1)).toBe(rows);
  });

  it('joins the messages of squashed commits until the user writes one', () => {
    const squashed = changeRow(changeRow(rows, 0, { action: 'Squash' }), 1, { action: 'Squash' });
    expect(resultingMessage(squashed, 2)).toBe('First\n\nSecond\n\nBody\n\nThird');
    expect(squashTarget(squashed, 0)?.commit.message).toBe('First');
    expect(editSteps(squashed)).toEqual([
      { commit: commits[2]?.id, action: 'Keep', message: 'First\n\nSecond\n\nBody\n\nThird' },
      { commit: commits[1]?.id, action: 'Squash', message: null },
      { commit: commits[0]?.id, action: 'Squash', message: null },
    ]);
    expect(resultingMessage(changeRow(squashed, 2, { message: 'All' }), 2)).toBe('All');
  });

  it('joins only the commits squashed into the same one and passes over dropped ones', () => {
    const edited = changeRow(changeRow(rows, 0, { action: 'Squash' }), 1, { action: 'Drop' });
    expect(resultingMessage(edited, 2)).toBe('First\n\nThird');
    const separate = changeRow(rows, 0, { action: 'Squash' });
    expect(resultingMessage(separate, 1)).toBe('Second\n\nBody\n\nThird');
    expect(hasNewMessage(separate, 2)).toBe(false);
  });

  it('leaves the message alone for a fixup commit', () => {
    const fixup = editRows([commit('b', 'fixup! First'), commit('a', 'First')]);
    expect(editSteps(changeRow(fixup, 0, { action: 'Squash' }))[0]?.message).toBeNull();
  });

  it('says what is missing', () => {
    const dropped = rows.map((row) => ({ ...row, action: 'Drop' as const }));
    expect(editProblem(dropped, commits)).toBe('At least one commit must stay.');
    expect(editProblem(changeRow(rows, 2, { action: 'Squash' }), commits)).toBe(
      'There is no commit below aaaaaaa to squash it into.',
    );
    expect(editProblem(changeRow(rows, 1, { message: ' ' }), commits)).toBe(
      'The message of bbbbbbb is empty.',
    );
  });
});
