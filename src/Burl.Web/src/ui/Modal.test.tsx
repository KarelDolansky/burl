import { cleanup, createEvent, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Modal } from './Modal';

function renderModal(props: Partial<Parameters<typeof Modal>[0]> = {}) {
  const onDismiss = vi.fn();
  render(
    <Modal label="Question" onDismiss={onDismiss} {...props}>
      <button type="button">First</button>
      <button type="button" disabled>
        Disabled
      </button>
      <button type="button">Last</button>
    </Modal>,
  );
  return { onDismiss, dialog: screen.getByRole('dialog', { name: 'Question' }) };
}

describe('Modal', () => {
  afterEach(() => {
    cleanup();
  });

  it('keeps Tab inside', () => {
    const { dialog } = renderModal();
    const first = screen.getByRole('button', { name: 'First' });
    const last = screen.getByRole('button', { name: 'Last' });

    last.focus();
    fireEvent.keyDown(last, { key: 'Tab' });
    expect(document.activeElement).toBe(first);

    fireEvent.keyDown(first, { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(last);

    dialog.focus();
    fireEvent.keyDown(dialog, { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(last);
  });

  it('is dismissed by Escape unless the dialog handles the key itself', () => {
    const { onDismiss, dialog } = renderModal();
    fireEvent.keyDown(dialog, { key: 'Escape' });
    expect(onDismiss).toHaveBeenCalledOnce();
    cleanup();

    const handled = renderModal({
      onKeyDown: (event) => {
        event.preventDefault();
      },
    });
    fireEvent.keyDown(handled.dialog, { key: 'Escape' });
    expect(handled.onDismiss).not.toHaveBeenCalled();
  });

  it('closes a picker, but not a question, on a click beside it, and keeps the focus', () => {
    const question = renderModal();
    const backdrop = question.dialog.parentElement as HTMLElement;
    const press = createEvent.mouseDown(backdrop);
    fireEvent(backdrop, press);
    expect(press.defaultPrevented).toBe(true);
    expect(question.onDismiss).not.toHaveBeenCalled();
    cleanup();

    const picker = renderModal({ layout: 'picker' });
    fireEvent.mouseDown(picker.dialog.parentElement as HTMLElement);
    expect(picker.onDismiss).toHaveBeenCalledOnce();
  });
});
