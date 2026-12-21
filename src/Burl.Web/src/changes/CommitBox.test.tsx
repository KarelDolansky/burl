import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { CommitBox, type CommitOperation } from './CommitBox';

const repoId = '00000000000000aa';

function renderBox(operation: CommitOperation | null, onCommit = vi.fn()) {
  render(
    <CommitBox
      repoId={repoId}
      head="a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1"
      operation={operation}
      stagedCount={0}
      pending={false}
      failure={null}
      onDismissFailure={() => undefined}
      onCommit={onCommit}
    />,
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
});
