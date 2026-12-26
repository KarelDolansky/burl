import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { LeftCommitsDialog } from './LeftCommitsDialog';

const commit = 'abcdef0123456789abcdef0123456789abcdef01';

function renderDialog(count: number | null, keepsReflog = true) {
  const answers = { onKeep: vi.fn(), onLeave: vi.fn(), onCancel: vi.fn() };
  render(
    <LeftCommitsDialog
      left={{ checkout: { kind: 'switch', branch: 'main' }, commit, count }}
      keepsReflog={keepsReflog}
      {...answers}
    />,
  );
  return answers;
}

describe('LeftCommitsDialog', () => {
  afterEach(cleanup);

  it.each([
    [1, 'Leave a commit behind?', 'abcdef0 is on no branch or tag.'],
    [2, 'Leave 2 commits behind?', 'abcdef0 and the commit before it are on no branch or tag.'],
    [4, 'Leave 4 commits behind?', 'abcdef0 and 3 commits before it are on no branch or tag.'],
    [null, 'Leave commits behind?', 'abcdef0 may be on no branch or tag. Git could not tell.'],
  ])('names the commits when there are %s of them', (count, title, text) => {
    renderDialog(count);

    expect(screen.getByRole('alertdialog', { name: title }).textContent).toContain(text);
  });

  it('says when nothing finds the commits later', () => {
    renderDialog(2, false);

    expect(screen.getByRole('alertdialog').textContent).toContain('nothing finds them after the switch');
  });

  it('offers to keep the commits before leaving them', () => {
    const { onKeep, onLeave } = renderDialog(1);

    fireEvent.click(screen.getByRole('button', { name: 'Keep it on a branch…' }));
    expect(onKeep).toHaveBeenCalledOnce();
    fireEvent.click(screen.getByRole('button', { name: 'Leave it' }));
    expect(onLeave).toHaveBeenCalledOnce();
  });
});
