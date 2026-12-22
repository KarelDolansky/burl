import { useEffect, useRef, type KeyboardEvent } from 'react';
import type { CommandSetting } from '../api/changes';
import { ErrorMessage } from '../ui/ErrorMessage';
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

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape' && !trustRepository.isPending) {
      event.preventDefault();
      onCancel();
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-start justify-center bg-black/30 pt-[18vh]">
      <div
        role="alertdialog"
        aria-modal="true"
        aria-labelledby="write-trust-title"
        aria-describedby="write-trust-detail"
        className="flex w-[520px] max-w-[calc(100vw-2rem)] flex-col gap-2 rounded-ui border border-border bg-panel p-4 shadow-lg"
        onKeyDown={onKeyDown}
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
      </div>
    </div>
  );
}
