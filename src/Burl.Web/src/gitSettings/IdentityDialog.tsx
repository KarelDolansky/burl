import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import type { EditableSettingName, SettingsOverview } from '../api/gitSettings';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { ErrorMessage } from '../ui/ErrorMessage';
import { Modal } from '../ui/Modal';
import { gitSettingsQuery } from './gitSettingsQuery';
import { settingTexts } from './settingTexts';
import { useGitSettingWrite } from './useGitSettingWrite';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';

const identity = ['UserName', 'UserEmail'] as const satisfies readonly EditableSettingName[];
type IdentitySetting = (typeof identity)[number];

/** Which of the two git does not have. */
function missingFrom({ editable }: SettingsOverview): IdentitySetting[] {
  return identity.filter(
    (name) => (editable.find((state) => state.name === name)?.current.value ?? '').trim() === '',
  );
}

/** Asks for the name and e-mail of the user, as far as git does not know them. */
export function IdentityDialog({
  repoId,
  onSaved,
  onClose,
}: {
  repoId: string;
  onSaved: () => void;
  onClose: () => void;
}) {
  const [isForAll, setIsForAll] = useState(true);
  const settings = useQuery({ ...gitSettingsQuery(repoId), refetchOnMount: 'always' });
  const [values, setValues] = useState<Record<IdentitySetting, string>>({ UserName: '', UserEmail: '' });
  const write = useGitSettingWrite(isForAll ? null : repoId, onSaved);
  const cancel = useRef<HTMLButtonElement>(null);
  const firstField = useRef<HTMLInputElement>(null);
  const missing =
    settings.isFetchedAfterMount && settings.data !== undefined ? missingFrom(settings.data) : null;
  const isReady = missing !== null;
  const canSave = !write.isPending && missing?.every((name) => values[name].trim() !== '') === true;

  useEffect(() => {
    (firstField.current ?? cancel.current)?.focus();
  }, [isReady]);

  const save = () => {
    if (!canSave) {
      return;
    }
    if (missing.length === 0) {
      onSaved();
    } else {
      write.mutate({ changes: missing.map((name) => ({ name, value: values[name].trim() })) });
    }
  };

  return (
    <>
      <Modal
        labelledBy="identity-title"
        describedBy="identity-detail"
        onDismiss={write.isPending ? undefined : onClose}
        onKeyDown={(event: KeyboardEvent) => {
          if (event.key === 'Enter' && event.target instanceof HTMLInputElement) {
            event.preventDefault();
            save();
          }
        }}
      >
        <h2 id="identity-title" className="font-semibold">
          Set your name and e-mail
        </h2>
        <p id="identity-detail" className="text-muted">
          Git writes them into every commit that you make, and everyone who gets the commit sees them.
        </p>
        {settings.error !== null && <ErrorMessage error={settings.error} />}
        {missing?.length === 0 && <p>Git knows both of them now.</p>}
        {missing?.map((name, index) => (
          <label key={name} className="grid grid-cols-[5rem_1fr] items-center gap-2">
            {settingTexts[name].label}
            <input
              ref={index === 0 ? firstField : undefined}
              type="text"
              className="h-7 min-w-0 rounded-ui border border-border bg-bg px-2"
              value={values[name]}
              disabled={write.isPending}
              spellCheck={false}
              autoComplete="off"
              onChange={(event) => {
                setValues({ ...values, [name]: event.target.value });
              }}
            />
          </label>
        ))}
        <fieldset className="flex flex-col gap-1" disabled={write.isPending || missing?.length === 0}>
          <legend className="sr-only">Where they are for</legend>
          {[
            { forAll: true, label: 'For all my repositories' },
            { forAll: false, label: 'Only for this repository' },
          ].map(({ forAll, label }) => (
            <label key={label} className="flex items-center gap-2">
              <input
                type="radio"
                name="identity-scope"
                className="accent-accent"
                checked={isForAll === forAll}
                onChange={() => {
                  setIsForAll(forAll);
                }}
              />
              {label}
            </label>
          ))}
        </fieldset>
        {write.error !== null && <ErrorMessage error={write.error} />}
        <div className="mt-2 flex justify-end gap-2">
          <button
            type="button"
            className="h-7 rounded-ui border border-accent bg-accent px-3 text-accent-text disabled:opacity-60"
            disabled={!canSave}
            onClick={save}
          >
            {write.isPending ? 'Saving…' : missing?.length === 0 ? 'OK' : 'Save'}
          </button>
          <button
            ref={cancel}
            type="button"
            className={buttonClass}
            disabled={write.isPending}
            onClick={onClose}
          >
            Cancel
          </button>
        </div>
      </Modal>
      {write.trustRequest !== null && (
        <WriteTrustDialog
          repoId={repoId}
          settings={write.trustRequest}
          onCancel={write.reset}
          onTrusted={() => {
            if (write.variables !== undefined) {
              write.mutate(write.variables);
            }
          }}
        />
      )}
    </>
  );
}
