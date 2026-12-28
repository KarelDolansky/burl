import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError, type Problem } from '../api/problem';
import { ErrorMessage } from '../ui/ErrorMessage';
import { RepairContext } from './repairContext';

function errorOf(kind: string, change: Partial<Problem> = {}): ApiError {
  return new ApiError('Commit', 409, {
    type: `https://burl.local/problems/${kind}`,
    title: 'Damaged',
    detail: 'Something is damaged.',
    ...change,
  });
}

describe('RepairAction', () => {
  afterEach(cleanup);

  it.each(['index-damaged', 'objects-damaged', 'contents-damaged', 'head-damaged', 'head-unreadable'])(
    'offers the repair for %s',
    (kind) => {
      const show = vi.fn();
      render(
        <RepairContext value={show}>
          <ErrorMessage error={errorOf(kind)} />
        </RepairContext>,
      );

      fireEvent.click(screen.getByRole('button', { name: 'Repair…' }));

      expect(show).toHaveBeenCalledOnce();
    },
  );

  it('offers the repair when git came upon a damaged object, and not for its other failures', () => {
    render(
      <RepairContext value={vi.fn()}>
        <ErrorMessage error={errorOf('git-command-failed', { isDamaged: false })} />
        <ErrorMessage error={errorOf('git-command-failed', { isDamaged: true })} />
        <ErrorMessage error={errorOf('head-unreadable', { stored: 'refs/heads/Main' })} />
      </RepairContext>,
    );

    expect(screen.getAllByRole('button', { name: 'Repair…' })).toHaveLength(1);
  });

  it('offers nothing in a repository that Burl only reads', () => {
    render(<ErrorMessage error={errorOf('index-damaged')} />);

    expect(screen.queryByRole('button')).toBeNull();
  });
});
