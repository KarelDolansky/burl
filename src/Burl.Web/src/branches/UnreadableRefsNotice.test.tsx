import { render } from '@testing-library/react';
import { expect, it } from 'vitest';
import { UnreadableRefsNotice } from './UnreadableRefsNotice';

it('names each ref with its problem', () => {
  const { container } = render(
    <UnreadableRefsNotice
      refs={[
        { fullName: 'refs/heads/topic', reason: 'Damaged' },
        { fullName: 'refs/heads/main (copy)', reason: 'InvalidName' },
        { fullName: 'refs/tags/v1', reason: 'MissingObject' },
      ]}
    />,
  );

  expect([...container.querySelectorAll('li')].map((item) => item.textContent)).toEqual([
    'refs/heads/topic: it names no commit',
    'refs/heads/main (copy): git does not allow the name',
    'refs/tags/v1: its commit is missing or damaged',
  ]);
  expect(container.textContent).toContain('git cannot read these 3 refs');
});
