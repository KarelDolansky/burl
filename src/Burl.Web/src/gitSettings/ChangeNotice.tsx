import { useEffect, useRef } from 'react';
import type { SettingChange } from '../api/gitSettings';
import { settingsButtonClass } from '../settings/fields';
import { ErrorMessage } from '../ui/ErrorMessage';
import { visibleText } from '../ui/visibleText';
import { choiceText, settingTexts } from './settingTexts';

/** The last change of a setting, as long as it can be undone. */
export interface LastChange {
  id: string;
  change: SettingChange;
  lostComments: readonly string[];
}

/** Says what was changed and offers to take it back. */
export function ChangeNotice({
  last: { change, lostComments },
  pending,
  isUndoing,
  error,
  onUndo,
  onDismiss,
}: {
  last: LastChange;
  /** Some change is being written. */
  pending: boolean;
  isUndoing: boolean;
  error: Error | null;
  onUndo: () => void;
  onDismiss: () => void;
}) {
  const { label } = settingTexts[change.name];
  const undo = useRef<HTMLButtonElement>(null);
  const hasUndone = useRef(false);

  useEffect(() => {
    // The button was disabled while it was undone, which takes the focus away.
    if (!isUndoing && hasUndone.current && document.activeElement === document.body) {
      undo.current?.focus();
    }
    hasUndone.current = isUndoing;
  }, [isUndoing]);

  return (
    <div className="w-full max-w-4xl px-6 pb-3">
      <section
        aria-label="Changed"
        aria-busy={isUndoing}
        className="flex flex-col gap-2 rounded-ui border border-border bg-panel-2 px-2.5 py-1.5 text-small"
      >
        <div className="flex items-start gap-2">
          <div role="status" className="min-w-0 flex-1 wrap-anywhere">
            <p>
              {change.value === null
                ? `“${label}” is not set there any more.`
                : `“${label}” is now: ${choiceText(change.name, change.value)}`}
            </p>
            {lostComments.length > 0 && (
              <p className="text-muted">
                Git writes the line without its comment:{' '}
                <code className="font-mono">{visibleText(lostComments.join(' '))}</code>
              </p>
            )}
          </div>
          <button
            ref={undo}
            type="button"
            className={settingsButtonClass}
            disabled={pending}
            onClick={onUndo}
          >
            {isUndoing ? 'Undoing…' : 'Undo'}
          </button>
          <button type="button" className={settingsButtonClass} disabled={pending} onClick={onDismiss}>
            Dismiss
          </button>
        </div>
        {error !== null && <ErrorMessage error={error} />}
      </section>
    </div>
  );
}
