import { useEffect, useRef, useState, type KeyboardEvent, type SyntheticEvent } from 'react';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';

/** Asks for the message of a new stash and whether untracked files go into it. */
export function StashDialog({
  onSubmit,
  onCancel,
}: {
  onSubmit: (message: string, includeUntracked: boolean) => void;
  onCancel: () => void;
}) {
  const input = useRef<HTMLInputElement>(null);
  const [message, setMessage] = useState('');
  const [includeUntracked, setIncludeUntracked] = useState(true);

  useEffect(() => {
    input.current?.focus();
  }, []);

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    onSubmit(message.trim(), includeUntracked);
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape') {
      event.preventDefault();
      onCancel();
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-start justify-center bg-black/30 pt-[18vh]">
      <form
        role="dialog"
        aria-modal="true"
        aria-labelledby="stash-title"
        className="flex w-[440px] max-w-[calc(100vw-2rem)] flex-col gap-2 rounded-ui border border-border bg-panel p-4 shadow-lg"
        onKeyDown={onKeyDown}
        onSubmit={submit}
      >
        <h2 id="stash-title" className="font-semibold">
          Stash the changes
        </h2>
        <p className="text-small text-muted">
          Saves the staged and unstaged changes and cleans the working tree. Ignored files stay.
        </p>
        <label className="flex flex-col gap-1 text-small">
          Message (optional)
          <input
            ref={input}
            value={message}
            className="h-7 rounded-ui border border-border bg-bg px-1"
            onChange={(event) => {
              setMessage(event.target.value);
            }}
          />
        </label>
        <label className="flex items-center gap-1 text-small">
          <input
            type="checkbox"
            checked={includeUntracked}
            onChange={(event) => {
              setIncludeUntracked(event.target.checked);
            }}
          />
          Include untracked files
        </label>
        <div className="mt-2 flex justify-end gap-2">
          <button
            type="submit"
            className={`${buttonClass} border-accent bg-accent text-accent-text hover:bg-accent`}
          >
            Stash
          </button>
          <button type="button" className={buttonClass} onClick={onCancel}>
            Cancel
          </button>
        </div>
      </form>
    </div>
  );
}
