import { useEffect, useRef, useState, type SyntheticEvent } from 'react';
import { Modal } from '../ui/Modal';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';

/** Asks for a branch name: for a new branch (with "switch to it") or to rename one. */
export function BranchNameDialog({
  title,
  detail,
  initialName,
  submitLabel,
  offerSwitch,
  onSubmit,
  onCancel,
}: {
  title: string;
  /** What the branch starts from or which branch is renamed. */
  detail: string;
  initialName: string;
  submitLabel: string;
  /** Show "Switch to the new branch" (checked). */
  offerSwitch: boolean;
  onSubmit: (name: string, switchTo: boolean) => void;
  onCancel: () => void;
}) {
  const input = useRef<HTMLInputElement>(null);
  const [name, setName] = useState(initialName);
  const [switchTo, setSwitchTo] = useState(true);
  const trimmed = name.trim();

  useEffect(() => {
    input.current?.select();
  }, []);

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (trimmed !== '') {
      onSubmit(trimmed, offerSwitch && switchTo);
    }
  };

  return (
    <Modal width="w-[440px]" labelledBy="branch-name-title" onDismiss={onCancel}>
      <form className="flex flex-col gap-2" onSubmit={submit}>
        <h2 id="branch-name-title" className="font-semibold">
          {title}
        </h2>
        <p className="truncate text-small text-muted" title={detail}>
          {detail}
        </p>
        <label className="flex flex-col gap-1 text-small">
          Branch name
          <input
            ref={input}
            value={name}
            spellCheck={false}
            className="h-7 rounded-ui border border-border bg-bg px-1 font-mono"
            onChange={(event) => {
              setName(event.target.value);
            }}
          />
        </label>
        {offerSwitch && (
          <label className="flex items-center gap-1 text-small">
            <input
              type="checkbox"
              checked={switchTo}
              onChange={(event) => {
                setSwitchTo(event.target.checked);
              }}
            />
            Switch to the new branch
          </label>
        )}
        <div className="mt-2 flex justify-end gap-2">
          <button
            type="submit"
            disabled={trimmed === ''}
            className={`${buttonClass} border-accent bg-accent text-accent-text hover:bg-accent`}
          >
            {submitLabel}
          </button>
          <button type="button" className={buttonClass} onClick={onCancel}>
            Cancel
          </button>
        </div>
      </form>
    </Modal>
  );
}
