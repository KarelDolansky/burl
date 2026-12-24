import { render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { preloadable } from './preloadable';

function Greeting({ name }: { name: string }) {
  return <p>Hello {name}</p>;
}

it('renders a preloaded view at once', async () => {
  const greeting = preloadable(() => Promise.resolve(Greeting));
  await greeting.preload();

  render(<greeting.View name="Alice" />);

  expect(screen.queryByText('Hello Alice')).not.toBeNull();
});

it('shows a note until the chunk of the view is loaded', async () => {
  const load = vi.fn(() => Promise.resolve(Greeting));
  const greeting = preloadable(load);

  render(<greeting.View name="Alice" />);

  expect(screen.queryByText('Loading…')).not.toBeNull();
  await screen.findByText('Hello Alice');
  expect(load).toHaveBeenCalledOnce();
});
