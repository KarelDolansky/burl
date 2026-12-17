import { gutterWidth, type Ribbon } from './ribbons';

const arrowSize = 16;
const ribbonClass = { added: 'fill-add-strong', deleted: 'fill-del-strong', modified: 'fill-mod-strong' };

/** Arrows that copy a hunk's lines from one editor into the other. */
export interface RibbonArrows {
  /** The editor the lines come from: `old` (left, arrow »), `new` (right, arrow «). */
  from: 'old' | 'new';
  label: (index: number) => string;
  title: string;
  onApply: (index: number) => void;
}

/** The gutter between two editors: one ribbon per visible hunk, optionally with an arrow on each (4.9). */
export function RibbonGutter({
  ribbons,
  hunkCount,
  height,
  arrows,
  testId,
}: {
  ribbons: readonly Ribbon[];
  hunkCount: number;
  /** Height of the editors, to keep arrows inside the gutter. */
  height: number;
  arrows: RibbonArrows | null;
  testId: string;
}) {
  return (
    <div className="relative h-full shrink-0 overflow-hidden border-x border-border bg-panel">
      <svg
        width={gutterWidth}
        className="h-full"
        role="img"
        aria-label={`${String(hunkCount)} ${hunkCount === 1 ? 'change' : 'changes'}`}
        data-testid={testId}
      >
        {ribbons.map((ribbon) => (
          <path
            key={ribbon.key}
            d={ribbon.d}
            className={`${ribbonClass[ribbon.kind]} opacity-80`}
            data-kind={ribbon.kind}
          />
        ))}
      </svg>
      {arrows !== null &&
        ribbons.map((ribbon) => {
          const middle = arrows.from === 'old' ? ribbon.oldMiddle : ribbon.newMiddle;
          return (
            <button
              key={ribbon.key}
              type="button"
              className={`absolute ${arrows.from === 'old' ? 'left-0.5' : 'right-0.5'} flex items-center justify-center rounded-sm bg-bg text-xs leading-none text-text shadow-sm ring-1 ring-border hover:bg-hover focus-visible:outline-2 focus-visible:outline-focus`}
              style={{
                width: arrowSize,
                height: arrowSize,
                top: Math.min(Math.max(middle - arrowSize / 2, 0), Math.max(height - arrowSize, 0)),
              }}
              aria-label={arrows.label(ribbon.key)}
              title={arrows.title}
              onClick={() => {
                arrows.onApply(ribbon.key);
              }}
            >
              {arrows.from === 'old' ? '»' : '«'}
            </button>
          );
        })}
    </div>
  );
}
