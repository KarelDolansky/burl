import type { RefLabel } from './refLabels';
import { visibleText } from '../ui/visibleText';

const colours: Record<RefLabel['kind'], string> = {
  head: 'var(--accent)',
  branch: 'var(--lane-0)',
  remote: 'var(--lane-2)',
  tag: 'var(--lane-1)',
};

/** Names up to this length are shown whole; longer ones give way first. */
const shortName = 12;

/** Ref label (docs/design.md): 18 px, 1 px border in its lane colour; the checked-out branch or HEAD is filled. */
export function RefLabelChip({ label }: { label: RefLabel }) {
  const colour = colours[label.kind];
  const text = visibleText(label.text);
  return (
    <span
      title={label.current ? `${text} (checked out)` : text}
      className={`inline-block h-[18px] max-w-48 truncate rounded-ui border px-1 text-[11px] leading-4 font-semibold ${
        text.length <= shortName ? 'shrink-0' : 'min-w-[5em]'
      }`}
      style={
        label.current
          ? { borderColor: 'var(--accent)', background: 'var(--accent)', color: 'var(--accent-text)' }
          : { borderColor: colour, color: `color-mix(in srgb, ${colour} 60%, var(--text))` }
      }
    >
      {text}
    </span>
  );
}

const shownInRow = 4;

/** The labels of a commit in one row: a few of them, then how many more, so the subject keeps its place. */
export function RefLabelRow({ labels }: { labels: readonly RefLabel[] }) {
  const shown = labels.length > shownInRow + 1 ? labels.slice(0, shownInRow) : labels;
  const hidden = labels.slice(shown.length);
  return (
    <span className="flex max-w-[60%] shrink-0 items-center gap-1">
      <span className="flex min-w-0 gap-1 overflow-hidden">
        {shown.map((label) => (
          <RefLabelChip key={label.key} label={label} />
        ))}
      </span>
      {hidden.length > 0 && (
        <span
          title={hidden.map((label) => visibleText(label.text)).join('\n')}
          className="shrink-0 text-[11px] font-semibold text-muted"
        >
          +{hidden.length}
        </span>
      )}
    </span>
  );
}
