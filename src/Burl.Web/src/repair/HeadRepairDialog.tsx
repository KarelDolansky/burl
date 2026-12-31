import { useMutation } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { repairHead, type HeadChoices, type HeadTarget } from '../api/repair';
import { ErrorMessage } from '../ui/ErrorMessage';
import { Modal } from '../ui/Modal';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';
const fieldClass = 'h-7 min-w-0 flex-1 rounded-ui border border-border bg-bg px-1';

/** The value of the commit in the list; no branch can have that name. */
const commitValue = ':commit';

function suggestionOf({ branch, commit, branches }: HeadChoices): string {
  if (commit !== null) {
    return commitValue;
  }
  return branch !== null && (branches.length === 0 || branches.includes(branch)) ? branch : '';
}

/** Asks for one of the branches that a damaged HEAD can have named; the one that the reflog tells is marked. */
function TargetField({
  choices,
  value,
  disabled,
  onChange,
}: {
  choices: HeadChoices;
  value: string;
  disabled: boolean;
  onChange: (value: string) => void;
}) {
  const { branches, commit } = choices;
  if (branches.length === 0 && commit === null) {
    return (
      <label className="flex items-center gap-2">
        Name of the branch
        <input
          className={`${fieldClass} font-mono`}
          value={value}
          disabled={disabled}
          spellCheck={false}
          autoComplete="off"
          onChange={(event) => {
            onChange(event.target.value);
          }}
        />
      </label>
    );
  }

  const suggested = suggestionOf(choices);
  return (
    <label className="flex items-center gap-2">
      Checked out
      <select
        className={fieldClass}
        value={value}
        disabled={disabled}
        onChange={(event) => {
          onChange(event.target.value);
        }}
      >
        {suggested === '' && (
          <option value="" disabled>
            Choose a branch
          </option>
        )}
        {commit !== null && (
          <option value={commitValue}>
            {commit.slice(0, 7)}, a commit without a branch (last checked out)
          </option>
        )}
        {branches.map((branch) => (
          <option key={branch} value={branch}>
            {branch}
            {branch === suggested && ' (last checked out)'}
          </option>
        ))}
      </select>
    </label>
  );
}

/**
 * Asks which branch was checked out in a repository whose HEAD is damaged, and has it written again. The dialog stays
 * open while `onRepaired` runs, and shows its failure too. What follows then is up to `onRepaired`.
 */
export function HeadRepairDialog({
  path,
  choices,
  onRepaired,
  onClose,
}: {
  path: string;
  choices: HeadChoices;
  /** Called with the id of the repair and what HEAD names now. */
  onRepaired: (id: string, target: HeadTarget) => Promise<void>;
  onClose: () => void;
}) {
  const [value, setValue] = useState(() => suggestionOf(choices));
  const [repaired, setRepaired] = useState<{ id: string; target: HeadTarget } | null>(null);
  const cancel = useRef<HTMLButtonElement>(null);
  const repair = useMutation({
    mutationFn: async (target: HeadTarget) => {
      const done = repaired ?? { id: await repairHead(path, target), target };
      setRepaired(done);
      await onRepaired(done.id, done.target);
    },
  });
  const name = value.trim();

  useEffect(() => {
    cancel.current?.focus();
  }, []);

  return (
    <Modal
      width="w-[560px]"
      labelledBy="head-repair-title"
      describedBy="head-repair-detail"
      onDismiss={repair.isPending ? undefined : onClose}
    >
      <h2 id="head-repair-title" className="font-semibold">
        Repair the repository
      </h2>
      <div id="head-repair-detail" className="flex flex-col gap-2">
        <p className="wrap-anywhere">
          The file HEAD of the repository in <code className="font-mono">{path}</code> is damaged. It says
          which branch is checked out.
        </p>
        <p className="text-muted">
          Burl writes this file again and changes nothing else. Your files, commits and branches are as they
          were.
        </p>
      </div>
      {choices.isInTables ? (
        <p>There is nothing to choose: git keeps the branch elsewhere in this repository.</p>
      ) : (
        <>
          <TargetField
            choices={choices}
            value={value}
            disabled={repair.isPending || repaired !== null}
            onChange={setValue}
          />
          <p className="text-small text-muted">
            With the wrong branch many files look changed. You can choose again then.
          </p>
        </>
      )}
      {repair.error !== null && <ErrorMessage error={repair.error} />}
      <div className="mt-2 flex justify-end gap-2">
        <button
          type="button"
          disabled={repair.isPending || (name === '' && !choices.isInTables)}
          className={`${buttonClass} border-accent bg-accent text-accent-text hover:bg-accent`}
          onClick={() => {
            repair.mutate(
              choices.isInTables
                ? { branch: null, commit: null }
                : name === commitValue
                  ? { branch: null, commit: choices.commit }
                  : { branch: name, commit: null },
            );
          }}
        >
          {repair.isPending ? 'Repairing…' : repaired === null ? 'Repair' : 'Try again'}
        </button>
        <button
          ref={cancel}
          type="button"
          disabled={repair.isPending}
          className={buttonClass}
          onClick={onClose}
        >
          Cancel
        </button>
      </div>
    </Modal>
  );
}
