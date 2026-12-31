import { Fragment, useId, useState, type ReactNode } from 'react';
import type { SettingItem } from './settingItems';
import { useSettingsSearch } from './settingsSearch';

export const settingsButtonClass =
  'h-6 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover disabled:text-muted disabled:hover:bg-bg';

const controlClass = 'h-7 rounded-ui border border-border bg-bg px-2 outline-none focus-visible:border-focus';

/** A titled part of the settings that the search shows or hides as a whole; `words` are what is in it. */
export function SettingsSection({
  title,
  words = [],
  children,
}: {
  title: string;
  words?: readonly string[];
  children: ReactNode;
}) {
  const id = useId();
  const isFound = useSettingsSearch();
  if (!isFound(title, ...words)) {
    return null;
  }
  return (
    <section aria-labelledby={id} className="flex flex-col gap-3">
      <h2 id={id} className="text-base font-semibold">
        {title}
      </h2>
      {children}
    </section>
  );
}

/** A titled group of settings: those that the search finds, or all of them when it finds the title. */
export function SettingsGroup({ title, settings }: { title: string; settings: readonly SettingItem[] }) {
  const isFound = useSettingsSearch();
  const found = settings.filter(({ texts }) => isFound(title, ...texts));
  return (
    found.length > 0 && (
      <SettingsSection title={title} words={found.flatMap(({ texts }) => texts)}>
        {found.map(({ label, field }) => (
          <Fragment key={label}>{field}</Fragment>
        ))}
      </SettingsSection>
    )
  );
}

/** One setting: its label on the left, the control on the right, an optional hint below. */
function Field({
  id,
  label,
  hint,
  children,
}: {
  id: string;
  label: string;
  hint?: string;
  children: ReactNode;
}) {
  return (
    <div className="grid grid-cols-[minmax(0,2fr)_minmax(0,3fr)] items-center gap-x-4 gap-y-1">
      <label htmlFor={id}>{label}</label>
      <div className="flex items-center gap-2">{children}</div>
      {hint !== undefined && <p className="col-start-2 text-small text-muted">{hint}</p>}
    </div>
  );
}

export interface SelectFieldProps<T extends string> {
  label: string;
  value: T;
  options: readonly { value: T; label: string }[];
  hint?: string;
  onChange: (value: T) => void;
}

export function SelectField<T extends string>({
  label,
  value,
  options,
  hint,
  onChange,
}: SelectFieldProps<T>) {
  const id = useId();
  return (
    <Field id={id} label={label} {...(hint === undefined ? {} : { hint })}>
      <select
        id={id}
        className={controlClass}
        value={value}
        onChange={(event) => {
          const chosen = options.find((option) => option.value === event.target.value);
          if (chosen !== undefined) {
            onChange(chosen.value);
          }
        }}
      >
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
    </Field>
  );
}

export function CheckboxField({
  label,
  checked,
  hint,
  onChange,
}: {
  label: string;
  checked: boolean;
  hint?: string;
  onChange: (checked: boolean) => void;
}) {
  const id = useId();
  return (
    <Field id={id} label={label} {...(hint === undefined ? {} : { hint })}>
      <input
        id={id}
        type="checkbox"
        className="size-4 accent-accent"
        checked={checked}
        onChange={(event) => {
          onChange(event.target.checked);
        }}
      />
    </Field>
  );
}

/**
 * A number setting, saved when the field loses the focus or Enter is pressed and the value is a number in range;
 * anything else goes back to the saved value.
 */
export function NumberField({
  label,
  value,
  min,
  max,
  step = 1,
  unit,
  onChange,
}: {
  label: string;
  value: number;
  min: number;
  max: number;
  step?: number;
  unit?: string;
  onChange: (value: number) => void;
}) {
  const id = useId();
  const [draft, setDraft] = useState<string | null>(null);
  const commit = () => {
    if (draft === null) {
      return;
    }
    const parsed = Number(draft);
    if (
      draft.trim() !== '' &&
      Number.isFinite(parsed) &&
      parsed >= min &&
      parsed <= max &&
      parsed !== value
    ) {
      onChange(parsed);
    }
    setDraft(null);
  };
  return (
    <Field id={id} label={label} hint={`${String(min)} to ${String(max)}`}>
      <input
        id={id}
        type="number"
        min={min}
        max={max}
        step={step}
        className={`${controlClass} w-24`}
        value={draft ?? String(value)}
        onChange={(event) => {
          setDraft(event.target.value);
        }}
        onBlur={commit}
        onKeyDown={(event) => {
          if (event.key === 'Enter') {
            commit();
          }
        }}
      />
      {unit !== undefined && <span className="text-muted">{unit}</span>}
    </Field>
  );
}

/** A text setting, saved when the field loses the focus or Enter is pressed. */
export function TextField({
  label,
  value,
  placeholder,
  hint,
  onChange,
}: {
  label: string;
  value: string;
  placeholder?: string;
  hint?: string;
  onChange: (value: string) => void;
}) {
  const id = useId();
  const [draft, setDraft] = useState<string | null>(null);
  const commit = () => {
    if (draft !== null && draft !== value) {
      onChange(draft);
    }
    setDraft(null);
  };
  return (
    <Field id={id} label={label} {...(hint === undefined ? {} : { hint })}>
      <input
        id={id}
        type="text"
        spellCheck={false}
        placeholder={placeholder}
        className={`${controlClass} w-full`}
        value={draft ?? value}
        onChange={(event) => {
          setDraft(event.target.value);
        }}
        onBlur={commit}
        onKeyDown={(event) => {
          if (event.key === 'Enter') {
            commit();
          }
        }}
      />
    </Field>
  );
}
