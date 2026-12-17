/** A toolbar button that switches a setting on and off. */
export function Toggle({
  label,
  pressed,
  onChange,
}: {
  label: string;
  pressed: boolean;
  onChange: (value: boolean) => void;
}) {
  return (
    <button
      type="button"
      aria-pressed={pressed}
      className={`h-6 rounded-ui border px-2 text-small ${pressed ? 'border-accent bg-select text-text' : 'border-border text-muted hover:bg-hover'}`}
      onClick={() => {
        onChange(!pressed);
      }}
    >
      {label}
    </button>
  );
}
