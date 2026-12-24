import type { RefLabel } from './refLabels';

const colours: Record<RefLabel['kind'], string> = {
  head: 'var(--accent)',
  branch: 'var(--lane-0)',
  remote: 'var(--lane-2)',
  tag: 'var(--lane-1)',
};

/** Ref label (docs/design.md): 18 px, 1 px border in its lane colour; the checked-out branch or HEAD is filled. */
export function RefLabelChip({ label }: { label: RefLabel }) {
  const colour = colours[label.kind];
  return (
    <span
      title={label.current ? `${label.text} (checked out)` : label.text}
      className="inline-flex h-[18px] max-w-48 shrink-0 items-center truncate rounded-ui border px-1 text-[11px] leading-none font-semibold"
      style={
        label.current
          ? { borderColor: 'var(--accent)', background: 'var(--accent)', color: 'var(--accent-text)' }
          : { borderColor: colour, color: `color-mix(in srgb, ${colour} 60%, var(--text))` }
      }
    >
      {label.text}
    </span>
  );
}
