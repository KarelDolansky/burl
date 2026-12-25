import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/problem';
import { ErrorMessage } from './ErrorMessage';

describe('ErrorMessage', () => {
  it('lists the files a problem is about', () => {
    render(
      <ErrorMessage
        error={
          new ApiError('Apply stash', 409, {
            title: 'Stash not applied',
            detail: 'Move or delete these files first.',
            paths: ['new/one.txt', 'two.txt'],
          })
        }
      />,
    );

    const text = screen.getByRole('alert').textContent;
    expect(text).toContain('Stash not applied');
    expect(text).toContain('new/one.txt\ntwo.txt');
  });

  it('shows a failed command and what it wrote once', () => {
    const standardError = 'fatal: bad object topic';
    const { container } = render(
      <ErrorMessage
        error={
          new ApiError('Read authors', 500, {
            title: 'git command failed',
            detail: `git log failed with exit code 128: ${standardError}`,
            command: 'git log',
            exitCode: 128,
            standardError,
          })
        }
      />,
    );

    const text = container.textContent;
    expect(text).toContain('exit code 128');
    expect(text.split(standardError)).toHaveLength(2);
    expect(text.split('git log')).toHaveLength(2);
  });

  it("shows git's output once when there is nothing to add to it", () => {
    const output = 'fatal: something went wrong';
    render(
      <ErrorMessage
        error={new ApiError('Fetch', 422, { title: 'git refused the change', detail: output, output })}
      />,
    );

    expect(screen.getAllByText(output)).toHaveLength(1);
  });
});
