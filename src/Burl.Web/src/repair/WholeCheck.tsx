import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { queryKeys } from '../api/queryKeys';
import { checkRepository } from '../api/repair';
import { ErrorMessage } from '../ui/ErrorMessage';

const buttonClass = 'h-6 shrink-0 rounded-ui border border-border px-2 text-small hover:bg-hover';

/** Has git look for everything that the branches, tags, stashes and reflogs need, on request. */
export function WholeCheck({ repoId }: { repoId: string }) {
  const [started, setStarted] = useState(false);
  const check = useQuery({
    queryKey: queryKeys.repositoryCheck(repoId),
    queryFn: ({ signal }) => checkRepository(repoId, signal),
    enabled: started,
    staleTime: Infinity,
    gcTime: 0,
  });

  if (!started) {
    return (
      <div className="flex items-center gap-2">
        <p className="min-w-0 flex-1 text-small text-muted">
          A check of all commits, folders and files looks for what is missing elsewhere. In a large repository
          it takes minutes.
        </p>
        <button
          type="button"
          className={buttonClass}
          onClick={() => {
            setStarted(true);
          }}
        >
          Check everything
        </button>
      </div>
    );
  }

  if (check.error !== null) {
    return <ErrorMessage error={check.error} />;
  }

  if (check.data === undefined) {
    return (
      <div role="status" className="flex items-center gap-2">
        <p className="min-w-0 flex-1 text-small text-muted">git checks all commits, folders and files…</p>
        <button
          type="button"
          className={buttonClass}
          onClick={() => {
            setStarted(false);
          }}
        >
          Stop
        </button>
      </div>
    );
  }

  const { isWhole, problems, count } = check.data;
  return isWhole ? (
    <p role="status">git has found everything that the branches, tags, stashes and reflogs need.</p>
  ) : (
    <div role="status" className="flex flex-col gap-1">
      <p>git has found problems:</p>
      <pre className="max-h-[22vh] overflow-auto rounded-ui border border-border bg-bg p-2 font-mono text-small whitespace-pre-wrap">
        {problems.join('\n')}
        {count > problems.length && `\nand ${String(count - problems.length)} more`}
      </pre>
    </div>
  );
}
