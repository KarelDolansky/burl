import { cleanup, render, screen } from '@testing-library/react';
import { useRef } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import { focusView, useViewList } from './viewFocus';

function List({ items }: { items: string[] }) {
  const list = useRef<HTMLDivElement>(null);
  useViewList(list, items.length > 0);
  return items.length === 0 ? null : (
    <div ref={list} role="listbox" aria-label="Items" tabIndex={0} data-view-list>
      {items.join(' ')}
    </div>
  );
}

function View({ items }: { items: string[] }) {
  return (
    <>
      <button type="button">Outside</button>
      <main tabIndex={-1}>
        <button type="button">Tool</button>
        <List items={items} />
      </main>
    </>
  );
}

describe('focusView', () => {
  afterEach(() => {
    cleanup();
  });

  it('focuses the main list of the view', () => {
    render(<View items={['a']} />);
    focusView(screen.getByRole('main'));
    expect(document.activeElement).toBe(screen.getByRole('listbox'));
  });

  it('waits on the view until the list is loaded', () => {
    const { rerender } = render(<View items={[]} />);
    focusView(screen.getByRole('main'));
    expect(document.activeElement).toBe(screen.getByRole('main'));

    rerender(<View items={['a']} />);
    expect(document.activeElement).toBe(screen.getByRole('listbox'));
  });

  it('leaves the focus alone when it moved on before the list was loaded', () => {
    const { rerender } = render(<View items={[]} />);
    focusView(screen.getByRole('main'));
    screen.getByRole('button', { name: 'Tool' }).focus();

    rerender(<View items={['a']} />);
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Tool' }));
  });
});
