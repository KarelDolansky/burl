import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ContextMenu } from './ContextMenu';

function renderMenu(onClose = vi.fn()) {
  const first = vi.fn();
  const third = vi.fn();
  render(
    <ContextMenu
      x={10}
      y={20}
      label="src/a.ts"
      onClose={onClose}
      actions={[
        { label: 'First', onSelect: first },
        { label: 'Second', onSelect: vi.fn(), disabled: true, title: 'Not now' },
        { label: 'Third', onSelect: third },
      ]}
    />,
  );
  return { first, third, onClose };
}

describe('ContextMenu', () => {
  afterEach(() => {
    cleanup();
  });

  it('moves through every action with the arrow keys, wrapping around', () => {
    renderMenu();
    const menu = screen.getByRole('menu', { name: 'src/a.ts' });

    expect(document.activeElement?.textContent).toBe('First');
    fireEvent.keyDown(menu, { key: 'ArrowDown' });
    expect(document.activeElement?.textContent).toBe('Second');
    fireEvent.keyDown(menu, { key: 'End' });
    expect(document.activeElement?.textContent).toBe('Third');
    fireEvent.keyDown(menu, { key: 'ArrowDown' });
    expect(document.activeElement?.textContent).toBe('First');
    fireEvent.keyDown(menu, { key: 'ArrowUp' });
    expect(document.activeElement?.textContent).toBe('Third');
  });

  it('keeps a disabled action focusable but does nothing when it is chosen', () => {
    const { onClose } = renderMenu();
    const second = screen.getByRole('menuitem', { name: 'Second' });

    fireEvent.click(second);

    expect(second.getAttribute('aria-disabled')).toBe('true');
    expect(second.getAttribute('title')).toBe('Not now');
    expect(onClose).not.toHaveBeenCalled();
  });

  it('closes before running the chosen action', () => {
    const order: string[] = [];
    const onClose = vi.fn(() => order.push('close'));
    const { third } = renderMenu(onClose);
    third.mockImplementation(() => order.push('third'));

    fireEvent.click(screen.getByRole('menuitem', { name: 'Third' }));

    expect(order).toEqual(['close', 'third']);
  });

  it('closes on Escape and on a pointer press outside', () => {
    const { onClose, first } = renderMenu();

    fireEvent.keyDown(screen.getByRole('menu'), { key: 'Escape' });
    fireEvent.pointerDown(document.body);
    fireEvent.pointerDown(screen.getByRole('menuitem', { name: 'First' }));

    expect(onClose).toHaveBeenCalledTimes(2);
    expect(first).not.toHaveBeenCalled();
  });
});
