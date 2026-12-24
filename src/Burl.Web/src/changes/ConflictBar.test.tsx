import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ChangeItem, ConflictKind } from './changeGroups';
import { ConflictBar } from './ConflictBar';

function renderBar(conflict: ConflictKind, more: Partial<ChangeItem> = {}, missing = false) {
  const onTake = vi.fn();
  const onResolve = vi.fn();
  render(
    <ConflictBar
      item={{
        key: 'conflicts:b.txt',
        group: 'conflicts',
        path: 'b.txt',
        originalPath: null,
        type: 'Conflict',
        isDirectory: false,
        conflict,
        ...more,
      }}
      missing={missing}
      pending={false}
      onMergeView={undefined}
      onTake={onTake}
      onResolve={onResolve}
    />,
  );
  return { onTake, onResolve };
}

function buttons(): (string | null)[] {
  return screen.getAllByRole('button').map((button) => button.textContent);
}

describe('ConflictBar', () => {
  afterEach(cleanup);

  it('offers to keep or to delete a file that one side deleted', () => {
    const { onTake, onResolve } = renderBar('DeletedByUs');

    expect(screen.getByRole('note').textContent).toContain(
      'HEAD deleted this file, the incoming version changed it.',
    );
    expect(buttons()).toEqual([
      'Delete the file as in HEAD…',
      'Use the incoming version…',
      'Mark as resolved',
    ]);
    fireEvent.click(screen.getByRole('button', { name: 'Delete the file as in HEAD…' }));
    expect(onTake).toHaveBeenCalledExactlyOnceWith('Head');
    fireEvent.click(screen.getByRole('button', { name: 'Mark as resolved' }));
    expect(onResolve).toHaveBeenCalledOnce();
  });

  it('says that the file is gone from the working tree', () => {
    renderBar('DeletedByThem', {}, true);
    expect(screen.getByRole('note').textContent).toContain('The working tree does not have it.');
    expect(buttons()).toContain('Delete the file as in the incoming version…');
  });

  it('leaves the choice of a submodule commit to the submodule', () => {
    renderBar('BothModified', { isSubmodule: true }, true);
    expect(screen.getByRole('note').textContent).toMatch(
      /^HEAD and the incoming version use different commits/,
    );
    expect(buttons()).toEqual(['Mark as resolved']);
  });

  it('has no version to take when both sides deleted the file', () => {
    renderBar('BothDeleted', {}, true);
    expect(buttons()).toEqual(['Mark as resolved']);
  });
});
