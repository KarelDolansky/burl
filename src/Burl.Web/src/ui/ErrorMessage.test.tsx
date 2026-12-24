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
});
