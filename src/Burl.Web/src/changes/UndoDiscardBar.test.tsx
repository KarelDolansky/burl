import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { UndoDiscardBar } from './UndoDiscardBar';
import type { LastDiscard } from './useWorkingTreeWrites';

const last: LastDiscard = { backupId: 'b1', paths: ['a.cs', 'b.cs'], stillChanged: [], cause: 'Discard' };

function show(changes: Partial<LastDiscard> = {}) {
  render(
    <UndoDiscardBar last={{ ...last, ...changes }} pending={false} onUndo={vi.fn()} onDismiss={vi.fn()} />,
  );
  return screen.getByRole('status').textContent;
}

describe('UndoDiscardBar', () => {
  afterEach(cleanup);

  it('offers to undo a discard', () => {
    expect(show()).toBe('Discarded the changes of 2 files.UndoDismiss');
  });

  it('says why a file is still in the list of changes', () => {
    expect(show({ stillChanged: ['a.cs'] })).toContain('a.cs stays in the list');
  });

  it('counts the other files', () => {
    expect(show({ stillChanged: ['a.cs', 'b.cs'] })).toContain('a.cs and 1 more stay in the list');
  });

  it('offers no undo without a copy', () => {
    show({ backupId: null, stillChanged: ['a.cs'] });

    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Dismiss' })).toBeDefined();
  });
});
