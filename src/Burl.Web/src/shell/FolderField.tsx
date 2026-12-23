import { useMutation } from '@tanstack/react-query';
import { useId, type RefObject } from 'react';
import { pickFolder } from '../api/appInfo';
import { ErrorMessage } from '../ui/ErrorMessage';

/** A field for the full path of a folder, with the window's folder dialog where there is one. */
export function FolderField({
  label,
  value,
  placeholder,
  canPickFolder,
  disabled,
  inputRef,
  onChange,
}: {
  label: string;
  value: string;
  placeholder: string;
  canPickFolder: boolean;
  disabled: boolean;
  inputRef?: RefObject<HTMLInputElement | null>;
  onChange: (folder: string) => void;
}) {
  const id = useId();
  const pick = useMutation({
    mutationFn: pickFolder,
    onSuccess: (chosen) => {
      if (chosen !== null) {
        onChange(chosen);
      }
    },
  });

  return (
    <div className="flex flex-col gap-1 text-small">
      <label htmlFor={id}>{label}</label>
      <div className="flex gap-2">
        <input
          id={id}
          ref={inputRef}
          value={value}
          placeholder={placeholder}
          disabled={disabled}
          spellCheck={false}
          autoComplete="off"
          className="h-7 min-w-0 flex-1 rounded-ui border border-border bg-bg px-2 font-mono disabled:text-muted"
          onChange={(event) => {
            onChange(event.target.value);
          }}
        />
        {canPickFolder && (
          <button
            type="button"
            disabled={disabled || pick.isPending}
            className="h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted"
            onClick={() => {
              pick.mutate();
            }}
          >
            Browse…
          </button>
        )}
      </div>
      {pick.error !== null && <ErrorMessage error={pick.error} />}
    </div>
  );
}
