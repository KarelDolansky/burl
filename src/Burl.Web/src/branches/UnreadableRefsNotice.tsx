import type { UnreadableRef } from '../api/history';
import { visibleText } from '../ui/visibleText';

const problems: Record<UnreadableRef['reason'], string> = {
  Damaged: 'it names no commit',
  InvalidName: 'git does not allow the name',
  MissingObject: 'its commit is missing or damaged',
};

/** Names the refs that git cannot follow to a commit: the lists of branches and the history leave them out. */
export function UnreadableRefsNotice({ refs }: { refs: readonly UnreadableRef[] }) {
  return (
    <div
      role="status"
      className="flex max-h-32 shrink-0 flex-col gap-1 overflow-y-auto border-b border-border bg-mod-bg px-pad py-1 text-small"
    >
      <p>
        git cannot read {refs.length === 1 ? 'this ref' : `these ${String(refs.length)} refs`}, so the
        branches and the history leave {refs.length === 1 ? 'it' : 'them'} out:
      </p>
      <ul>
        {refs.map((ref) => (
          <li key={ref.fullName}>
            <code className="font-mono select-all">{visibleText(ref.fullName)}</code>: {problems[ref.reason]}
          </li>
        ))}
      </ul>
      {refs.some((ref) => ref.reason !== 'InvalidName' && ref.fullName.startsWith('refs/heads/')) && (
        <p className="text-muted">Older commits of a damaged branch may be under “Lost commits…”.</p>
      )}
    </div>
  );
}
