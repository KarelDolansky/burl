import { cleanup, createEvent, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect, useRef, useState } from 'react';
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

/** A dialog that focuses its field, as every dialog of the application does. */
function Dialog({ name, onDismiss, onNext }: { name: string; onDismiss: () => void; onNext?: () => void }) {
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => {
    field.current?.focus();
  }, []);
  return (
    <Modal label={name} onDismiss={onDismiss}>
      <input ref={field} aria-label={`${name} field`} />
      <button type="button" onClick={onNext}>
        Next
      </button>
    </Modal>
  );
}

function Dialogs({ onClosed }: { onClosed?: () => void }) {
  const [open, setOpen] = useState<'none' | 'first' | 'second'>('none');
  const close = () => {
    setOpen('none');
    onClosed?.();
  };
  return (
    <>
      <button
        type="button"
        onClick={() => {
          setOpen('first');
        }}
      >
        Open
      </button>
      <button type="button">Other</button>
      {open === 'first' && (
        <Dialog
          name="First"
          onDismiss={close}
          onNext={() => {
            setOpen('second');
          }}
        />
      )}
      {open === 'second' && <Dialog name="Second" onDismiss={close} />}
    </>
  );
}

function openFirst(onClosed?: () => void) {
  render(<Dialogs {...(onClosed === undefined ? {} : { onClosed })} />);
  const opener = screen.getByRole('button', { name: 'Open' });
  opener.focus();
  fireEvent.click(opener);
  expect(document.activeElement).toBe(screen.getByRole('textbox', { name: 'First field' }));
  return opener;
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

  it('returns the focus to where it was', async () => {
    const opener = openFirst();

    fireEvent.keyDown(screen.getByRole('textbox', { name: 'First field' }), { key: 'Escape' });

    await waitFor(() => {
      expect(document.activeElement).toBe(opener);
    });
  });

  it('returns the focus past a dialog that was replaced by another', async () => {
    const opener = openFirst();
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    const field = screen.getByRole('textbox', { name: 'Second field' });
    await Promise.resolve();
    expect(document.activeElement).toBe(field);

    fireEvent.keyDown(field, { key: 'Escape' });

    await waitFor(() => {
      expect(document.activeElement).toBe(opener);
    });
  });

  it('leaves the focus where the caller put it', async () => {
    openFirst(() => {
      screen.getByRole('button', { name: 'Other' }).focus();
    });

    fireEvent.keyDown(screen.getByRole('textbox', { name: 'First field' }), { key: 'Escape' });
    await Promise.resolve();

    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Other' }));
  });
});
