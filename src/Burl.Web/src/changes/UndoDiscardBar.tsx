import type { LastDiscard } from './useWorkingTreeWrites';

const buttonClass = 'rounded-ui border border-border px-2 text-small hover:bg-hover disabled:opacity-60';

function describe({ paths, cause }: LastDiscard): string {
  const files = `${String(paths.length)} ${paths.length === 1 ? 'file' : 'files'}`;
  return cause === 'Discard' ? `Discarded the changes of ${files}.` : `Replaced ${files} with one side.`;
}

function describeStillChanged(paths: string[]): string {
  const [first] = paths;
  const files = paths.length === 1 ? String(first) : `${String(first)} and ${String(paths.length - 1)} more`;
  const [stay, them] = paths.length === 1 ? ['stays', 'it'] : ['stay', 'them'];
  return `${files} ${stay} in the list: the repository does not have ${them} in the form that .gitattributes asks for (line endings, encoding, or a filter such as Git LFS). Commit ${them} once to end that.`;
}

/**
 * Offers to undo the last discard until it is undone, dismissed or replaced by the next discard, and says why files stay
 * in the list of changes.
 */
export function UndoDiscardBar({
  last,
  pending,
  onUndo,
  onDismiss,
}: {
  last: LastDiscard;
  pending: boolean;
  onUndo: () => void;
  onDismiss: () => void;
}) {
  return (
    <div
      role="status"
      className="flex shrink-0 flex-col gap-1 border-t border-border bg-select px-pad py-1 text-small"
    >
      <div className="flex items-center gap-2">
        <span className="min-w-0 flex-1 truncate">{describe(last)}</span>
        {last.backupId !== null && (
          <button type="button" className={buttonClass} disabled={pending} onClick={onUndo}>
            Undo
          </button>
        )}
        <button type="button" className={buttonClass} disabled={pending} onClick={onDismiss}>
          Dismiss
        </button>
      </div>
      {last.stillChanged.length > 0 && (
        <p className="break-words" title={last.stillChanged.join('\n')}>
          {describeStillChanged(last.stillChanged)}
        </p>
      )}
    </div>
  );
}
