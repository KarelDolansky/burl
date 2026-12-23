import { useState, type SyntheticEvent } from 'react';
import { Modal } from '../ui/Modal';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover';

/** Asks for the name of a new tag and an optional message, which makes it an annotated one. */
export function TagDialog({
  detail,
  onSubmit,
  onCancel,
}: {
  /** What gets the tag. */
  detail: string;
  onSubmit: (name: string, message: string | null) => void;
  onCancel: () => void;
}) {
  const [name, setName] = useState('');
  const [message, setMessage] = useState('');
  const trimmed = name.trim();

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (trimmed !== '') {
      onSubmit(trimmed, message.trim() === '' ? null : message);
    }
  };

  return (
    <Modal width="w-[440px]" labelledBy="tag-title" onDismiss={onCancel}>
      <form className="flex flex-col gap-2" onSubmit={submit}>
        <h2 id="tag-title" className="font-semibold">
          New tag
        </h2>
        <p className="truncate text-small text-muted" title={detail}>
          {detail}
        </p>
        <label className="flex flex-col gap-1 text-small">
          Tag name
          <input
            autoFocus
            value={name}
            spellCheck={false}
            className="h-7 rounded-ui border border-border bg-bg px-1 font-mono"
            onChange={(event) => {
              setName(event.target.value);
            }}
          />
        </label>
        <label className="flex flex-col gap-1 text-small">
          Message (optional)
          <textarea
            value={message}
            rows={3}
            className="resize-y rounded-ui border border-border bg-bg px-1 py-0.5 font-mono"
            onChange={(event) => {
              setMessage(event.target.value);
            }}
          />
          <span className="text-muted">
            With a message the tag also records you and the date (an annotated tag).
          </span>
        </label>
        <div className="mt-2 flex justify-end gap-2">
          <button
            type="submit"
            disabled={trimmed === ''}
            className={`${buttonClass} border-accent bg-accent text-accent-text hover:bg-accent disabled:opacity-60`}
          >
            Create
          </button>
          <button type="button" className={buttonClass} onClick={onCancel}>
            Cancel
          </button>
        </div>
      </form>
    </Modal>
  );
}
