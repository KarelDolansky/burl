import { useEffect, useRef } from 'react';
import type { CommandSetting } from '../api/changes';
import { ErrorMessage } from '../ui/ErrorMessage';
import { Modal } from '../ui/Modal';
import { useTrustRepository } from '../workspace/useTrustRepository';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';

/**
 * Asked when a change was refused because the repository has hooks, drivers or other settings that could make git
 * run a program while changing it. Trusting the repository runs the change again.
 */
export function WriteTrustDialog({
  repoId,
  settings,
  onTrusted,
  onCancel,
}: {
  repoId: string;
  settings: readonly CommandSetting[];
  onTrusted: () => void;
  onCancel: () => void;
}) {
  const cancel = useRef<HTMLButtonElement>(null);
  const trustRepository = useTrustRepository(repoId);

  useEffect(() => {
    cancel.current?.focus();
  }, []);

  return (
    <Modal
      role="alertdialog"
      width="w-[520px]"
      labelledBy="write-trust-title"
      describedBy="write-trust-detail"
      onDismiss={trustRepository.isPending ? undefined : onCancel}
    >
      <h2 id="write-trust-title" className="font-semibold">
        Trust this repository to change it?
      </h2>
      <div id="write-trust-detail" className="flex flex-col gap-2">
        <p>Changing this repository can run programs because of its hooks and settings:</p>
        <ul className="flex max-h-48 flex-col gap-1 overflow-y-auto text-small">
          {settings.map((setting) => (
            <li key={`${setting.origin}\n${setting.key}\n${setting.value}`} className="flex flex-col">
              <code className="font-mono break-all">
                {setting.key} = {setting.value}
              </code>
              <span className="text-muted">{setting.origin}</span>
            </li>
          ))}
        </ul>
        <p className="text-muted">Trust only repositories whose hooks and settings you know.</p>
      </div>
      {trustRepository.error !== null && <ErrorMessage error={trustRepository.error} />}
      <div className="mt-2 flex justify-end gap-2">
        <button
          type="button"
          disabled={trustRepository.isPending}
          className={`${buttonClass} border-accent bg-accent text-accent-text hover:bg-accent`}
          onClick={() => {
            trustRepository.mutate(undefined, { onSuccess: onTrusted });
          }}
        >
          Trust and continue
        </button>
        <button
          ref={cancel}
          type="button"
          disabled={trustRepository.isPending}
          className={buttonClass}
          onClick={onCancel}
        >
          Cancel
        </button>
      </div>
    </Modal>
  );
}
