import { gutterWidth, type Ribbon } from './ribbons';

const buttonSize = 18;
const ribbonClass = {
  added: 'fill-add-strong stroke-add-mark',
  deleted: 'fill-del-strong stroke-del-mark',
  modified: 'fill-mod-strong stroke-mod-mark',
  conflict: 'fill-del-strong stroke-del-mark',
};

/** A button on each ribbon that acts on its hunk, such as copying its lines into the other editor or staging it. */
export interface RibbonAction {
  /** The edge of the gutter the button sits on, level with the middle of the hunk in that side's editor. */
  side: 'old' | 'new';
  symbol: string;
  label: (index: number) => string;
  /** The tooltip; when `disabledReason` is set, that is shown instead. */
  title: string;
  /** Why the action cannot run on this hunk now, or null. */
  disabledReason: (index: number) => string | null;
  onApply: (index: number) => void;
}

/** The gutter between two editors: one ribbon per visible hunk, with the given actions on each (4.9). */
export function RibbonGutter({
  ribbons,
  hunkCount,
  height,
  actions,
  testId,
}: {
  ribbons: readonly Ribbon[];
  hunkCount: number;
  /** Height of the editors, to keep the buttons inside the gutter. */
  height: number;
  actions: readonly RibbonAction[];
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
          <path key={ribbon.key} d={ribbon.d} className={ribbonClass[ribbon.kind]} data-kind={ribbon.kind} />
        ))}
      </svg>
      {actions.map((action) =>
        ribbons.map((ribbon) => {
          const middle = action.side === 'old' ? ribbon.oldMiddle : ribbon.newMiddle;
          const disabledReason = action.disabledReason(ribbon.key);
          return (
            <button
              key={`${action.side}-${String(ribbon.key)}`}
              type="button"
              className={`absolute ${action.side === 'old' ? 'left-px' : 'right-px'} flex items-center justify-center rounded-sm border border-border bg-bg text-xs leading-none text-text shadow-sm hover:bg-hover focus-visible:outline-2 focus-visible:outline-focus disabled:text-muted disabled:hover:bg-bg`}
              style={{
                width: buttonSize,
                height: buttonSize,
                top: Math.min(Math.max(middle - buttonSize / 2, 0), Math.max(height - buttonSize, 0)),
              }}
              aria-label={action.label(ribbon.key)}
              title={disabledReason ?? action.title}
              disabled={disabledReason !== null}
              onClick={() => {
                action.onApply(ribbon.key);
              }}
            >
              {action.symbol}
            </button>
          );
        }),
      )}
    </div>
  );
}
