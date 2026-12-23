import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import type { CommitResult } from '../api/changes';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { CommitBox, type CommitOperation } from './CommitBox';

const repoId = '00000000000000aa';

function renderBox(operation: CommitOperation | null, onCommit = vi.fn(), onUndoCommit = vi.fn()) {
  render(
    <RepositoryStatesProvider>
      <CommitBox
        repoId={repoId}
        head="a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1"
        operation={operation}
        stagedCount={0}
        pending={false}
        failure={null}
        onDismissFailure={() => undefined}
        onCommit={onCommit}
        onUndoCommit={onUndoCommit}
      />
    </RepositoryStatesProvider>,
  );
  return onCommit;
}

function message(): HTMLTextAreaElement {
  return screen.getByRole<HTMLTextAreaElement>('textbox', { name: 'Commit message' });
}

describe('CommitBox', () => {
  afterEach(() => {
    cleanup();
    sessionStorage.clear();
  });

  it("starts a merge from git's message and commits it without staged changes", () => {
    const onCommit = renderBox({ kind: 'Merge', message: "Merge branch 'feature'", conflicts: 0 });

    expect(message().value).toBe("Merge branch 'feature'");
    expect(screen.getByRole('checkbox').hasAttribute('disabled')).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: 'Commit merge' }));

    expect(onCommit).toHaveBeenCalledWith("Merge branch 'feature'", false, expect.any(Function));
  });

  it('keeps the draft over the merge message', () => {
    sessionStorage.setItem(`burl.commit-draft.${repoId}`, 'My own words');
    renderBox({ kind: 'Merge', message: "Merge branch 'feature'", conflicts: 0 });

    expect(message().value).toBe('My own words');
  });

  it('does not commit while conflicts are left or during a rebase', () => {
    renderBox({ kind: 'Merge', message: "Merge branch 'feature'", conflicts: 2 });
    expect(screen.getByRole('button', { name: 'Commit merge' }).getAttribute('title')).toBe(
      'Mark the conflicts as resolved first.',
    );
    cleanup();

    renderBox({ kind: 'Rebase', message: null, conflicts: 0 });
    fireEvent.change(message(), { target: { value: 'Fix' } });
    expect(screen.getByRole('button', { name: 'Commit' }).getAttribute('title')).toBe(
      'A rebase is in progress: continue it instead.',
    );
  });

  it('undoes the commit just made, also before the new HEAD is read', () => {
    const onUndoCommit = vi.fn();
    const committed: CommitResult = { id: 'b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2', summary: 'First' };
    renderBox(
      null,
      vi.fn((_message: string, _amend: boolean, onCommitted: (result: CommitResult) => void) => {
        onCommitted(committed);
      }),
      onUndoCommit,
    );
    const undo = screen.getByRole('button', { name: 'Undo last commit' });

    fireEvent.click(undo);
    expect(onUndoCommit).toHaveBeenLastCalledWith('a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1');

    fireEvent.click(screen.getByRole('checkbox', { name: 'Amend last commit' }));
    fireEvent.change(message(), { target: { value: 'First' } });
    fireEvent.click(screen.getByRole('button', { name: 'Amend' }));
    expect(screen.getByRole('status').textContent).toContain('First');
    fireEvent.click(undo);

    expect(onUndoCommit).toHaveBeenLastCalledWith(committed.id);
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('clears the message after the commit, but not one written meanwhile', () => {
    const results: ((result: CommitResult) => void)[] = [];
    renderBox(
      { kind: 'Merge', message: null, conflicts: 0 },
      vi.fn((_message: string, _amend: boolean, onCommitted: (result: CommitResult) => void) => {
        results.push(onCommitted);
      }),
    );
    const committed: CommitResult = { id: 'b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2', summary: 'First' };

    fireEvent.change(message(), { target: { value: 'First' } });
    fireEvent.click(screen.getByRole('button', { name: 'Commit merge' }));
    act(() => {
      results[0]?.(committed);
    });
    expect(message().value).toBe('');

    fireEvent.change(message(), { target: { value: 'Second' } });
    fireEvent.click(screen.getByRole('button', { name: 'Commit merge' }));
    fireEvent.change(message(), { target: { value: 'Third' } });
    act(() => {
      results[1]?.(committed);
    });
    expect(message().value).toBe('Third');
    expect(sessionStorage.getItem(`burl.commit-draft.${repoId}`)).toBe('Third');
  });

  it('stays empty when the merge message is deleted', () => {
    renderBox({ kind: 'Merge', message: "Merge branch 'feature'", conflicts: 0 });

    fireEvent.change(message(), { target: { value: '' } });

    expect(message().value).toBe('');
  });
});
