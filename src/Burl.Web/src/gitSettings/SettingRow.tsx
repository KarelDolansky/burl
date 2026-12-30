import { useEffect, useId, useRef, useState } from 'react';
import type { EditableSettingState } from '../api/gitSettings';
import { settingsButtonClass } from '../settings/fields';
import { ErrorMessage } from '../ui/ErrorMessage';
import { visibleText } from '../ui/visibleText';
import { OriginBadge } from './OriginBadge';
import { choiceText, notSetText, settingTexts } from './settingTexts';

const controlClass =
  'h-7 w-full min-w-0 rounded-ui border border-border bg-bg px-2 outline-none focus-visible:border-focus disabled:text-muted';

/** The value of the entry for a setting that is not set; no choice has a colon. */
const notSet = ':not-set';

/** Where the value comes from, and what holds without the one in the file that Burl changes. */
function Origin({
  state: { name, current, otherwise, isFromFile },
  file,
  onRemove,
  disabled,
}: {
  state: EditableSettingState;
  file: string | null;
  onRemove: () => void;
  disabled: boolean;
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
          Remove
        </button>
      )}
    </div>
  );
}

/** One setting: a new value is written with Save, never by choosing it alone. */
export function SettingRow({
  state,
  file,
  disabled,
  isWritten,
  error,
  onChange,
  onDismissError,
}: {
  state: EditableSettingState;
  /** The file that Burl changes; null when it only shows the settings. */
  file: string | null;
  disabled: boolean;
  /** The change that is being written is one of this setting. */
  isWritten: boolean;
  error: Error | null;
  /** Writes the value, or takes the setting out of the file for null; `onWritten` is called when that is done. */
  onChange: (value: string | null, onWritten: () => void) => void;
  onDismissError: () => void;
}) {
  const id = useId();
  const control = useRef<HTMLSelectElement & HTMLInputElement>(null);
  const row = useRef<HTMLFormElement>(null);
  const needsFocus = useRef(false);
  const [draft, setDraft] = useState<string | null>(null);
  const { name, key, choices, current } = state;
  const { label, hint, isNote } = settingTexts[name];
  const isSet = current.origin !== 'Default';
  const hasChoices = choices.length > 0;
  const shown = isSet ? (current.value ?? '') : hasChoices ? notSet : '';
  const value = draft ?? shown;
  const wanted = value.trim();
  const isEdited = value !== shown;
  const isLocked = disabled || file === null;
  const forget = () => {
    setDraft(null);
  };
  const cancel = () => {
    forget();
    if (error !== null) {
      onDismissError();
    }
    control.current?.focus();
  };
  const write = (next: string | null) => {
    needsFocus.current = true;
    onChange(next, forget);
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
          onChange={(event) => {
            setDraft(event.target.value);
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
          spellCheck={false}
          autoComplete="off"
          onChange={(event) => {
            setDraft(event.target.value);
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
            Save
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
          onRemove={() => {
            write(null);
          }}
        />
      )}
      {hint !== undefined && (
        <p
          className={`col-span-full text-small ${isNote === true ? 'rounded-ui bg-mod-bg px-2 py-1' : 'text-muted'}`}
        >
          {hint}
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
