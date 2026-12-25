import { cleanup, render } from '@testing-library/react';
import { useContext, useLayoutEffect } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { KeyboardContext, type KeyboardContextValue } from './keyboardContext';
import { KeyboardProvider } from './KeyboardProvider';
import { noOverrides, type ShortcutOverrides } from './keymap';
import { useCommand } from './useCommand';
import { Modal } from '../ui/Modal';

function Handler({ id, run, enabled = true }: { id: string; run: () => void; enabled?: boolean }) {
  useCommand(id, run, enabled);
  return null;
}

/** Dispatches a key press on `target` (bubbling to the window); returns whether a listener prevented its default. */
function press(init: KeyboardEventInit, target: EventTarget = document.body): boolean {
  return !target.dispatchEvent(new KeyboardEvent('keydown', { bubbles: true, cancelable: true, ...init }));
}

const ctrlW = { key: 'w', code: 'KeyW', ctrlKey: true };

/** Presses the combination when React commits a new `round`, before effects that wait for the browser to paint. */
function PressOnCommit({ round, init }: { round: number; init: KeyboardEventInit }) {
  useLayoutEffect(() => {
    if (round > 0) {
      press(init);
    }
  }, [round, init]);
  return null;
}

describe('KeyboardProvider', () => {
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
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

  it('repeats a command a few times a second while its keys are held', () => {
    const close = vi.fn();
    const now = vi.spyOn(performance, 'now');
    render(
      <KeyboardProvider overrides={noOverrides}>
        <Handler id="tab.close" run={close} />
      </KeyboardProvider>,
    );

    const pressAt = (time: number, repeat: boolean) => {
      now.mockReturnValue(time);
      expect(press({ ...ctrlW, repeat })).toBe(true);
    };
    pressAt(1000, false);
    pressAt(1030, true);
    pressAt(1060, true);
    expect(close).toHaveBeenCalledTimes(1);
    pressAt(1130, true);
    expect(close).toHaveBeenCalledTimes(2);
    pressAt(1160, false);
    expect(close).toHaveBeenCalledTimes(3);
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

  it('runs the handler of the last commit for a key pressed before the browser paints', () => {
    const calls: string[] = [];
    const tree = (repoId: string, round: number) => (
      <KeyboardProvider overrides={noOverrides}>
        <Handler
          id="tab.close"
          run={() => {
            calls.push(repoId);
          }}
        />
        <PressOnCommit round={round} init={ctrlW} />
      </KeyboardProvider>
    );
    const view = render(tree('fixture', 0));

    view.rerender(tree('second', 1));

    expect(calls).toEqual(['second']);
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

  it('runs a command by id and says which commands have a handler', () => {
    const close = vi.fn();
    const rendered: KeyboardContextValue[] = [];
    function Probe() {
      rendered.push(useContext(KeyboardContext));
      return null;
    }
    render(
      <KeyboardProvider overrides={noOverrides}>
        <Handler id="tab.close" run={close} />
        <Handler id="fileList.openDiff" run={close} />
        <Handler id="diff.nextChange" run={close} enabled={false} />
        <Probe />
      </KeyboardProvider>,
    );
    const keyboard = rendered.at(-1);
    if (keyboard === undefined) {
      throw new Error('The probe did not render.');
    }

    expect(keyboard.isAvailable('tab.close')).toBe(true);
    expect(keyboard.isAvailable('diff.nextChange')).toBe(false);
    expect(keyboard.isAvailable('fileList.openDiff')).toBe(false);
    expect(keyboard.run('diff.nextChange')).toBe(false);
    expect(keyboard.run('tab.close')).toBe(true);
    expect(close).toHaveBeenCalledTimes(1);
  });

  it('runs nothing while a modal dialog is open, and keeps the press from the browser', () => {
    const close = vi.fn();
    const content = (open: boolean) => (
      <KeyboardProvider overrides={noOverrides}>
        <Handler id="tab.close" run={close} />
        {open && (
          <Modal label="Question" onDismiss={undefined}>
            <button type="button">OK</button>
          </Modal>
        )}
      </KeyboardProvider>
    );
    const view = render(content(true));

    expect(press(ctrlW)).toBe(true);
    expect(close).not.toHaveBeenCalled();

    view.rerender(content(false));
    press(ctrlW);
    expect(close).toHaveBeenCalledOnce();
  });
});
