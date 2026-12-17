import { cleanup, render } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { KeyboardProvider } from './KeyboardProvider';
import { noOverrides, type ShortcutOverrides } from './keymap';
import { useCommand } from './useCommand';

function Handler({ id, run, enabled = true }: { id: string; run: () => void; enabled?: boolean }) {
  useCommand(id, run, enabled);
  return null;
}

/** Dispatches a key press on `target` (bubbling to the window); returns whether a listener prevented its default. */
function press(init: KeyboardEventInit, target: EventTarget = document.body): boolean {
  return !target.dispatchEvent(new KeyboardEvent('keydown', { bubbles: true, cancelable: true, ...init }));
}

const ctrlW = { key: 'w', code: 'KeyW', ctrlKey: true };

describe('KeyboardProvider', () => {
  afterEach(() => {
    cleanup();
  });

  it('runs the handler of the command bound to the combination', () => {
    const close = vi.fn();
    render(
      <KeyboardProvider overrides={noOverrides}>
        <Handler id="tab.close" run={close} />
      </KeyboardProvider>,
    );

    expect(press(ctrlW)).toBe(true);
    expect(close).toHaveBeenCalledOnce();
    expect(press({ key: 'x', code: 'KeyX', ctrlKey: true })).toBe(false);
  });

  it('follows the overrides', () => {
    const close = vi.fn();
    const overrides: ShortcutOverrides = { 'tab.close': ['Ctrl+F4'] };
    render(
      <KeyboardProvider overrides={overrides}>
        <Handler id="tab.close" run={close} />
      </KeyboardProvider>,
    );

    expect(press(ctrlW)).toBe(false);
    expect(press({ key: 'F4', code: 'F4', ctrlKey: true })).toBe(true);
    expect(close).toHaveBeenCalledOnce();
  });

  it('runs the latest handler and returns to the previous one when it goes away', () => {
    const outer = vi.fn();
    const inner = vi.fn();
    const view = render(
      <KeyboardProvider overrides={noOverrides}>
        <Handler id="file.save" run={outer} />
        <Handler id="file.save" run={inner} />
      </KeyboardProvider>,
    );
    press({ key: 's', code: 'KeyS', ctrlKey: true });

    view.rerender(
      <KeyboardProvider overrides={noOverrides}>
        <Handler id="file.save" run={outer} />
      </KeyboardProvider>,
    );
    press({ key: 's', code: 'KeyS', ctrlKey: true });

    expect(inner).toHaveBeenCalledOnce();
    expect(outer).toHaveBeenCalledOnce();
  });

  it('leaves the key alone when no enabled handler exists', () => {
    const open = vi.fn();
    render(
      <KeyboardProvider overrides={noOverrides}>
        <Handler id="diff.openInEditor" run={open} enabled={false} />
      </KeyboardProvider>,
    );

    expect(press({ key: 'F4', code: 'F4' })).toBe(false);
    expect(open).not.toHaveBeenCalled();
  });

  it('leaves typing in text fields and handled presses alone', () => {
    const next = vi.fn();
    const view = render(
      <KeyboardProvider overrides={{ 'diff.nextChange': ['J', 'F7'] }}>
        <Handler id="diff.nextChange" run={next} />
        <input aria-label="Search" />
      </KeyboardProvider>,
    );
    const input = view.getByRole('textbox', { name: 'Search' });

    expect(press({ key: 'j', code: 'KeyJ' }, input)).toBe(false);
    expect(press({ key: 'F7', code: 'F7' }, input)).toBe(true);
    expect(press({ key: 'j', code: 'KeyJ' })).toBe(true);
    input.addEventListener('keydown', (event) => {
      event.preventDefault();
    });
    press({ key: 'F7', code: 'F7' }, input);

    expect(next).toHaveBeenCalledTimes(2);
  });

  it('does not run commands of focused lists from the window', () => {
    const openDiff = vi.fn();
    render(
      <KeyboardProvider overrides={noOverrides}>
        <Handler id="fileList.openDiff" run={openDiff} />
      </KeyboardProvider>,
    );

    expect(press({ key: 'd', code: 'KeyD', ctrlKey: true })).toBe(false);
    expect(openDiff).not.toHaveBeenCalled();
  });
});
