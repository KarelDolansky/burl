import { useState } from 'react';
import type { ResetMode } from '../api/branches';
import { ChoiceDialog } from '../ui/ChoiceDialog';

const modes: readonly { mode: ResetMode; label: string; detail: string }[] = [
  {
    mode: 'KeepUnstaged',
    label: 'Keep the changes',
    detail: 'The changes of the commits that leave the branch stay in the working tree. Nothing is staged.',
  },
  {
    mode: 'KeepStaged',
    label: 'Keep the changes staged',
    detail: 'They stay in the working tree and are ready to commit again.',
  },
  {
    mode: 'Drop',
    label: 'Drop the changes',
    detail:
      'The files go back to the chosen commit. Your changes that are not committed stay; git refuses when they touch the same files.',
  },
];

/** Asks what happens to the changes of the commits that leave the branch when it moves to another commit. */
export function ResetDialog({
  branch,
  label,
  keepsReflog,
  onConfirm,
  onCancel,
}: {
  /** The branch to move, or null for a detached HEAD. */
  branch: string | null;
  /** The commit it moves to. */
  label: string;
  keepsReflog: boolean;
  onConfirm: (mode: ResetMode) => void;
  onCancel: () => void;
}) {
  const [mode, setMode] = useState<ResetMode>('KeepUnstaged');
  return (
    <ChoiceDialog
      title={`Reset ${branch ?? 'HEAD'} to ${label}?`}
      choices={[
        {
          label: 'Reset',
          destructive: mode === 'Drop',
          onSelect: () => {
            onConfirm(mode);
          },
        },
      ]}
      onCancel={onCancel}
    >
      <p className="text-muted">
        The commits after it leave the branch.{' '}
        {keepsReflog
          ? 'Only git’s reflog still finds them, for a limited time, unless another branch or a tag has them.'
          : 'This repository keeps no reflog, so nothing finds them any more unless another branch or a tag has them.'}
      </p>
      <fieldset className="mt-1 flex flex-col gap-1">
        <legend className="sr-only">Changes of the commits that leave the branch</legend>
        {modes.map((option) => (
          <label key={option.mode} className="flex items-start gap-2">
            <input
              type="radio"
              name="reset-mode"
              className="mt-1 accent-accent"
              checked={mode === option.mode}
              onChange={() => {
                setMode(option.mode);
              }}
            />
            <span>
              {option.label}
              <span className="block text-small text-muted">{option.detail}</span>
            </span>
          </label>
        ))}
      </fieldset>
    </ChoiceDialog>
  );
}
