import { useEffect, useId, useRef } from 'react';
import type { EditableSettingState, ListedSetting } from '../api/gitSettings';
import { settingsButtonClass } from '../settings/fields';
import { ErrorMessage } from '../ui/ErrorMessage';
import { visibleText } from '../ui/visibleText';
import { OriginBadge } from './OriginBadge';
import { choiceText, notSetText, settingTexts } from './settingTexts';

const controlClass =
  'h-7 w-full min-w-0 rounded-ui border border-border bg-bg px-2 outline-none focus-visible:border-focus disabled:text-muted';

/** The value of the entry for a setting that is not set; no choice has a colon. */
const notSet = ':not-set';

/** How many of the settings that count more are named. */
const shownStronger = 3;

/** Where the value comes from, and what holds without the one in the file that Burl changes. */
function Origin({
  state: { name, current, otherwise, isFromFile },
  file,
  onRemove,
  disabled,
  isWritten,
}: {
  state: EditableSettingState;
  file: string | null;
  onRemove: () => void;
  disabled: boolean;
  isWritten: boolean;
}) {
  const isElsewhere = otherwise !== null && !isFromFile;
  return (
    <div className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-0.5 text-small text-muted">
      <OriginBadge origin={current.origin} />
      {current.file !== null && <span className="wrap-anywhere">{visibleText(current.file)}</span>}
      {otherwise !== null && !isElsewhere && otherwise.origin !== 'Default' && (
        <span className="wrap-anywhere">instead of {choiceText(name, otherwise.value ?? '')}</span>
      )}
      {isElsewhere && <span className="wrap-anywhere">It is also in {file}, without effect.</span>}
      {otherwise !== null && (
        <button
          type="button"
          className="text-accent hover:underline disabled:text-muted disabled:no-underline"
          title={`Take it out of ${file ?? 'the file'}`}
          disabled={disabled}
          onClick={onRemove}
        >
          {isWritten ? 'Removing…' : 'Remove'}
        </button>
      )}
    </div>
  );
}

/** One setting: a new value is written with Save, never by choosing it alone. */
export function SettingRow({
  state,
  stronger,
  file,
  disabled,
  isWritten,
  error,
  draft,
  onDraft,
  onChange,
  onDismissError,
}: {
  state: EditableSettingState;
  /** The settings that hold instead of this one where they apply. */
  stronger: readonly ListedSetting[];
  /** The file that Burl changes; null when it only shows the settings. */
  file: string | null;
  disabled: boolean;
  /** The change that is being written is one of this setting. */
  isWritten: boolean;
  error: Error | null;
  /** The new value that is not written yet; null when there is none. */
  draft: string | null;
  onDraft: (value: string | null) => void;
  /** Writes the value, or takes the setting out of the file for null. */
  onChange: (value: string | null) => void;
  onDismissError: () => void;
}) {
  const id = useId();
  const control = useRef<HTMLSelectElement & HTMLInputElement>(null);
  const row = useRef<HTMLFormElement>(null);
  const needsFocus = useRef(false);
  const { name, key, choices, current } = state;
  const { label, hint, isNote } = settingTexts[name];
  const isSet = current.origin !== 'Default';
  const hasChoices = choices.length > 0;
  const shown = isSet ? (current.value ?? '') : hasChoices ? notSet : '';
  const value = draft ?? shown;
  const wanted = value.trim();
  const isEdited = value !== shown;
  const isLocked = disabled || file === null;
  const hintId = hint === undefined ? undefined : `${id}-hint`;
  const strongerId = stronger.length === 0 ? undefined : `${id}-stronger`;
  const description = [hintId, strongerId].filter((part) => part !== undefined).join(' ') || undefined;
  const edit = (next: string) => {
    onDraft(next === shown ? null : next);
  };
  const cancel = () => {
    onDraft(null);
    if (error !== null) {
      onDismissError();
    }
    control.current?.focus();
  };
  const write = (next: string | null) => {
    needsFocus.current = true;
    onChange(next);
  };

  useEffect(() => {
    if (disabled) {
      needsFocus.current = isWritten;
      return;
    }
    // The button that was pressed is disabled during the write, and gone after it. It can keep the focus until then.
    const focused = document.activeElement;
    if (needsFocus.current && (focused === null || focused === document.body)) {
      needsFocus.current = false;
      control.current?.focus();
    } else if (row.current?.contains(focused) !== true) {
      needsFocus.current = false;
    }
  }, [disabled, isWritten, isEdited]);

  return (
    <form
      ref={row}
      aria-label={label}
      aria-busy={isWritten}
      className="grid grid-cols-[minmax(0,16rem)_minmax(0,17rem)_minmax(0,1fr)] items-center gap-x-3.5 gap-y-1 border-t border-border px-2.5 py-1.5"
      onSubmit={(event) => {
        event.preventDefault();
        if (isEdited && wanted !== '' && !isLocked) {
          write(wanted);
        }
      }}
      onKeyDown={(event) => {
        if (event.key === 'Escape' && isEdited && !disabled) {
          event.preventDefault();
          cancel();
        }
      }}
    >
      <div className="min-w-0">
        <label htmlFor={id}>{label}</label>
        <div className="truncate font-mono text-small text-muted">{key}</div>
      </div>
      {hasChoices ? (
        <select
          ref={control}
          id={id}
          className={controlClass}
          value={value}
          disabled={isLocked}
          aria-describedby={description}
          onChange={(event) => {
            edit(event.target.value);
          }}
        >
          {!isSet && <option value={notSet}>{notSetText(name, current)}</option>}
          {isSet && !choices.includes(shown) && <option value={shown}>{choiceText(name, shown)}</option>}
          {choices.map((choice) => (
            <option key={choice} value={choice}>
              {choiceText(name, choice)}
            </option>
          ))}
        </select>
      ) : (
        <input
          ref={control}
          id={id}
          type="text"
          className={controlClass}
          value={value}
          placeholder={isSet ? '' : notSetText(name, current)}
          disabled={isLocked}
          aria-describedby={description}
          spellCheck={false}
          autoComplete="off"
          onChange={(event) => {
            edit(event.target.value);
          }}
        />
      )}
      {isEdited ? (
        <div className="flex items-center gap-2">
          <button
            type="submit"
            className="h-6 rounded-ui border border-accent bg-accent px-2 text-small text-accent-text disabled:opacity-60"
            disabled={isLocked || wanted === ''}
          >
            {isWritten ? 'Saving…' : 'Save'}
          </button>
          <button type="button" className={settingsButtonClass} disabled={disabled} onClick={cancel}>
            Cancel
          </button>
        </div>
      ) : (
        <Origin
          state={state}
          file={file}
          disabled={isLocked}
          isWritten={isWritten}
          onRemove={() => {
            write(null);
          }}
        />
      )}
      {hint !== undefined && (
        <p
          id={hintId}
          className={`col-span-full text-small ${isNote === true ? 'rounded-ui bg-mod-bg px-2 py-1' : 'text-muted'}`}
        >
          {hint}
        </p>
      )}
      {stronger.length > 0 && (
        <p id={strongerId} className="col-span-full text-small wrap-anywhere text-muted">
          Counts more where it applies:{' '}
          <code className="font-mono">
            {stronger
              .slice(0, shownStronger)
              .map(
                ({ key: strongerKey, value: held }) =>
                  `${visibleText(strongerKey)} = ${visibleText(held ?? '')}`,
              )
              .join(', ')}
          </code>
          {stronger.length > shownStronger && ` and ${String(stronger.length - shownStronger)} more`}
        </p>
      )}
      {error !== null && (
        <div className="col-span-full flex items-start gap-2">
          <div className="min-w-0 flex-1">
            <ErrorMessage error={error} />
          </div>
          {!isEdited && (
            <button type="button" className={settingsButtonClass} onClick={cancel}>
              Dismiss
            </button>
          )}
        </div>
      )}
    </form>
  );
}
