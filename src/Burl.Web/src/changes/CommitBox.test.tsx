import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { CommitResult } from '../api/changes';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { RepositoryStates } from '../app/repositoryStates';
import { RepositoryStatesContext } from '../app/repositoryStatesContext';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { json, mockApi } from '../test/mockApi';
import { CommitBox, type CommitOperation } from './CommitBox';

const repoId = '00000000000000aa';

function renderBox(
  operation: CommitOperation | null,
  onCommit = vi.fn(),
  onUndoCommit = vi.fn(),
  help: { template?: string; recentMessages?: string[]; stagedCount?: number; conflicts?: number } = {},
) {
  render(
    <RepositoryStatesProvider>
      <CommitBox
        repoId={repoId}
        branch="main"
        head="a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1"
        operation={operation}
        stagedCount={0}
        conflicts={0}
        pending={false}
        failure={null}
        onDismissFailure={() => undefined}
        onCommit={onCommit}
        onUndoCommit={onUndoCommit}
        {...help}
      />
    </RepositoryStatesProvider>,
  );
  return onCommit;
}

function message(): HTMLTextAreaElement {
  return screen.getByRole<HTMLTextAreaElement>('textbox', { name: 'Commit message' });
}

describe('CommitBox', () => {
  let respond: (response: Response) => void;

  beforeEach(() => {
    vi.stubGlobal(
      'fetch',
      vi.fn(
        () =>
          new Promise<Response>((resolve) => {
            respond = resolve;
          }),
      ),
    );
  });

  afterEach(() => {
    cleanup();
    sessionStorage.clear();
    vi.unstubAllGlobals();
  });

  it("starts a merge from git's message and commits it without staged changes", () => {
    const onCommit = renderBox({
      kind: 'Merge',
      isRead: true,
      message: "Merge branch 'feature'",
      waiting: false,
    });

    expect(message().value).toBe("Merge branch 'feature'");
    expect(screen.getByRole('checkbox').hasAttribute('disabled')).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: 'Commit merge' }));

    expect(onCommit).toHaveBeenCalledWith('main', "Merge branch 'feature'", null, expect.any(Function));
  });

  it('starts from the template, which has to be filled in, and again after the commit', () => {
    const onCommit = vi.fn(
      (
        _branch: string | null,
        _message: string,
        _amends: string | null,
        onCommitted: (result: CommitResult) => void,
      ) => {
        onCommitted({ id: 'b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2', summary: 'Fix' });
      },
    );
    renderBox(null, onCommit, vi.fn(), { template: 'Why:', stagedCount: 1 });

    expect(message().value).toBe('Why:');
    expect(screen.getByRole('button', { name: 'Commit 1' }).getAttribute('title')).toBe(
      'Fill in the commit template.',
    );

    fireEvent.change(message(), { target: { value: 'Fix\n\nWhy: it broke' } });
    fireEvent.click(screen.getByRole('button', { name: 'Commit 1' }));

    expect(onCommit).toHaveBeenCalledOnce();
    expect(message().value).toBe('Why:');

    fireEvent.change(message(), { target: { value: '' } });
    expect(message().value).toBe('');
  });

  it('fills in the message of the commit that is amended', async () => {
    renderBox(null);

    fireEvent.click(screen.getByRole('checkbox', { name: 'Amend last commit' }));
    await act(async () => {
      respond(Response.json({ message: 'Add retry queue\n' }));
      await Promise.resolve();
    });

    await waitFor(() => {
      expect(message().value).toBe('Add retry queue');
    });
  });

  describe('amending', () => {
    const first = 'a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1';
    const second = 'b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2';
    const messages: Record<string, string> = { [first]: 'First\n', [second]: 'Second\n' };

    function renderAt(onCommit = vi.fn()) {
      mockApi(
        Object.fromEntries(
          Object.entries(messages).map(([commit, text]) => [
            `GET /api/repos/${repoId}/commit/${commit}`,
            () => json({ message: text }),
          ]),
        ),
      );
      const states = new RepositoryStates();
      const box = (head: string, shown = true) => (
        <RepositoryStatesContext value={states}>
          {shown && (
            <CommitBox
              repoId={repoId}
              branch="main"
              head={head}
              operation={null}
              stagedCount={1}
              conflicts={0}
              pending={false}
              failure={null}
              onDismissFailure={() => undefined}
              onCommit={onCommit}
              onUndoCommit={() => undefined}
            />
          )}
        </RepositoryStatesContext>
      );
      const { rerender } = render(box(first));
      return {
        onCommit,
        show: (head: string, shown?: boolean) => {
          rerender(box(head, shown));
        },
      };
    }

    const checkbox = () => screen.getByRole<HTMLInputElement>('checkbox', { name: 'Amend last commit' });

    const filledWith = (text: string) =>
      waitFor(() => {
        expect(message().value).toBe(text);
      });

    it('takes the commit just made, also before the new HEAD is read', async () => {
      const { onCommit } = renderAt(
        vi.fn(
          (
            _branch: string | null,
            _message: string,
            _amends: string | null,
            onCommitted: (result: CommitResult) => void,
          ) => {
            onCommitted({ id: second, summary: 'Second' });
          },
        ),
      );
      fireEvent.change(message(), { target: { value: 'Second' } });
      fireEvent.click(screen.getByRole('button', { name: 'Commit 1' }));

      fireEvent.click(checkbox());
      await filledWith('Second');
      fireEvent.click(screen.getByRole('button', { name: 'Amend' }));

      expect(onCommit).toHaveBeenLastCalledWith('main', 'Second', second, expect.any(Function));
    });

    it('stays chosen when the view is left, also before the message arrived', async () => {
      const { onCommit, show } = renderAt();
      fireEvent.click(checkbox());
      show(first, false);
      show(first);

      expect(checkbox().checked).toBe(true);
      await filledWith('First');
      show(first, false);
      show(first);
      fireEvent.click(screen.getByRole('button', { name: 'Amend' }));

      expect(onCommit).toHaveBeenCalledWith('main', 'First', first, expect.any(Function));
      fireEvent.click(checkbox());
      expect(message().value).toBe('');
    });

    it('is given up with the message it filled in when another commit became the last one', async () => {
      const { show } = renderAt();
      fireEvent.click(checkbox());
      await filledWith('First');

      show(second);

      expect(checkbox().checked).toBe(false);
      expect(message().value).toBe('');
    });

    it('keeps the words of the user when it is given up', async () => {
      const { show } = renderAt();
      fireEvent.click(checkbox());
      await filledWith('First');
      fireEvent.change(message(), { target: { value: 'First, better' } });

      show(second);

      expect(checkbox().checked).toBe(false);
      expect(message().value).toBe('First, better');
    });
  });

  it('leaves the box empty when amending was switched off before the message arrived', async () => {
    renderBox(null);
    const amend = screen.getByRole('checkbox', { name: 'Amend last commit' });

    fireEvent.click(amend);
    fireEvent.click(amend);
    await act(async () => {
      respond(Response.json({ message: 'Add retry queue\n' }));
      await new Promise((resolve) => setTimeout(resolve, 0));
    });

    expect(message().value).toBe('');
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('waits until it is known which commit is merged', () => {
    renderBox({ kind: 'Merge', isRead: false, message: null, waiting: false });

    fireEvent.change(message(), { target: { value: 'Merge the feature' } });

    const button = screen.getByRole<HTMLButtonElement>('button', { name: 'Commit merge' });
    expect(button.disabled).toBe(true);
    expect(button.title).toContain('The state of the merge is not read yet.');
  });

  it('does not mix the template into a merge', () => {
    renderBox({ kind: 'Merge', isRead: true, message: null, waiting: false }, vi.fn(), vi.fn(), {
      template: 'Why:',
    });

    expect(message().value).toBe('');
  });

  it('picks a recent message and gives the replaced draft back', () => {
    renderBox(null, vi.fn(), vi.fn(), { recentMessages: ['Second\n\nBody', 'First'] });
    fireEvent.change(message(), { target: { value: 'My own words' } });
    const pick = (name: string) => {
      fireEvent.click(screen.getByRole('button', { name: 'Recent messages' }));
      fireEvent.click(screen.getByRole('menuitem', { name }));
    };

    pick('Second');
    expect(message().value).toBe('Second\n\nBody');
    pick('Your message: My own words');
    expect(message().value).toBe('My own words');
  });

  it('counts the characters of the first line', () => {
    renderBox(null);
    fireEvent.change(message(), { target: { value: `Přidá 👨‍👩‍👧\n${'x'.repeat(100)}` } });
    expect(screen.getByText('7/72')).toBeDefined();
  });

  it('keeps the draft over the merge message', () => {
    sessionStorage.setItem(
      `burl.commit-draft.${repoId}`,
      JSON.stringify({ message: 'My own words', amendment: null }),
    );
    renderBox({ kind: 'Merge', isRead: true, message: "Merge branch 'feature'", waiting: false });

    expect(message().value).toBe('My own words');
  });

  it('does not commit while conflicts are left or during a rebase', () => {
    renderBox(
      { kind: 'Merge', isRead: true, message: "Merge branch 'feature'", waiting: false },
      vi.fn(),
      vi.fn(),
      {
        conflicts: 2,
      },
    );
    expect(screen.getByRole('button', { name: 'Commit merge' }).getAttribute('title')).toBe(
      'Mark the conflicts as resolved first.',
    );
    cleanup();

    renderBox({ kind: 'Rebase', isRead: true, message: null, waiting: false });
    fireEvent.change(message(), { target: { value: 'Fix' } });
    expect(screen.getByRole('button', { name: 'Commit' }).getAttribute('title')).toBe(
      'A rebase is in progress: continue it instead.',
    );
  });

  it('does not commit conflicts of a stash, which is no operation in progress', () => {
    renderBox(null, vi.fn(), vi.fn(), { conflicts: 1, stagedCount: 1 });
    fireEvent.change(message(), { target: { value: 'Fix' } });
    expect(screen.getByRole('button', { name: 'Commit 1' }).getAttribute('title')).toBe(
      'Mark the conflicts as resolved first.',
    );
  });

  it('says how to end a cherry-pick that has nothing to commit', () => {
    renderBox({ kind: 'CherryPick', isRead: true, message: 'Fix', waiting: false });
    expect(screen.getByRole('button', { name: 'Commit cherry-pick' }).getAttribute('title')).toBe(
      'Nothing is staged: stage changes or abort the cherry-pick.',
    );
    cleanup();

    renderBox({ kind: 'CherryPick', isRead: true, message: null, waiting: true });
    expect(screen.getByRole('button', { name: 'Commit cherry-pick' }).getAttribute('title')).toBe(
      'Continue the cherry-pick with the next commit.',
    );
  });

  it('undoes the commit just made, also before the new HEAD is read', () => {
    const onUndoCommit = vi.fn();
    const committed: CommitResult = { id: 'b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2', summary: 'First' };
    renderBox(
      null,
      vi.fn(
        (
          _branch: string | null,
          _message: string,
          _amends: string | null,
          onCommitted: (result: CommitResult) => void,
        ) => {
          onCommitted(committed);
        },
      ),
      onUndoCommit,
    );
    const undo = screen.getByRole('button', { name: 'Undo last commit' });

    fireEvent.click(undo);
    expect(onUndoCommit).toHaveBeenLastCalledWith('main', 'a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1');

    fireEvent.click(screen.getByRole('checkbox', { name: 'Amend last commit' }));
    fireEvent.change(message(), { target: { value: 'First' } });
    fireEvent.click(screen.getByRole('button', { name: 'Amend' }));
    expect(screen.getByRole('status').textContent).toContain('First');
    fireEvent.click(undo);

    expect(onUndoCommit).toHaveBeenLastCalledWith('main', committed.id);
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('undoes the last commit after the branch was moved back to where the commit was made', () => {
    const onUndoCommit = vi.fn();
    const box = (head: string) => (
      <RepositoryStatesProvider>
        <CommitBox
          repoId={repoId}
          branch="main"
          head={head}
          operation={null}
          stagedCount={1}
          conflicts={0}
          pending={false}
          failure={null}
          onDismissFailure={() => undefined}
          onCommit={(_branch, _message, _amends, onCommitted) => {
            onCommitted({ id: 'new', summary: 'New' });
          }}
          onUndoCommit={onUndoCommit}
        />
      </RepositoryStatesProvider>
    );
    const { rerender } = render(box('old'));
    fireEvent.change(message(), { target: { value: 'New' } });
    fireEvent.click(screen.getByRole('button', { name: 'Commit 1' }));

    rerender(box('new'));
    rerender(box('old'));
    fireEvent.click(screen.getByRole('button', { name: 'Undo last commit' }));

    expect(onUndoCommit).toHaveBeenCalledWith('main', 'old');
  });

  it('clears the message after the commit, but not one written meanwhile', () => {
    const results: ((result: CommitResult) => void)[] = [];
    renderBox(
      { kind: 'Merge', isRead: true, message: null, waiting: false },
      vi.fn(
        (
          _branch: string | null,
          _message: string,
          _amends: string | null,
          onCommitted: (result: CommitResult) => void,
        ) => {
          results.push(onCommitted);
        },
      ),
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
    expect(JSON.parse(sessionStorage.getItem(`burl.commit-draft.${repoId}`) ?? '')).toEqual({
      message: 'Third',
      amendment: null,
    });
  });

  it('stays empty when the merge message is deleted', () => {
    renderBox({ kind: 'Merge', isRead: true, message: "Merge branch 'feature'", waiting: false });

    fireEvent.change(message(), { target: { value: '' } });

    expect(message().value).toBe('');
  });
});
