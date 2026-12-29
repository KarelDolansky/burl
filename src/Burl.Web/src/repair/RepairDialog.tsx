import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import {
  inspectDamage,
  repairRepository,
  undoRepair,
  type BrokenObject,
  type IndexCondition,
  type RepairPlan,
  type RepairResult,
} from '../api/repair';
import { useWriteRunner } from '../app/useWriteRunner';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { ErrorMessage } from '../ui/ErrorMessage';
import { Modal } from '../ui/Modal';
import { BrokenObjectList } from './BrokenObjectList';
import { HeadRepairDialog } from './HeadRepairDialog';
import { useLastRepair } from './lastRepair';
import { RepairContext } from './repairContext';
import { WholeCheck } from './WholeCheck';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';
const primaryClass = `${buttonClass} border-accent bg-accent text-accent-text hover:bg-accent`;

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' });

/** What else only the index knew. */
const indexLoss = (
  <>
    If a stash that you applied left conflicts, they are not listed any more: look for{' '}
    <code className="font-mono">{'<<<<<<<'}</code> in your files. Files that git was told to ignore changes in
    (<code className="font-mono">skip-worktree</code>, <code className="font-mono">assume-unchanged</code>)
    show their changes again.
  </>
);

/** What happens to a damaged index, or why nothing does. */
const indexTexts: Record<Exclude<IndexCondition, 'Whole'>, ReactNode> = {
  Repairable: (
    <>
      Burl writes it again from the last commit. What was staged is not staged then; your files stay as they
      are. {indexLoss}
    </>
  ),
  HeadUnreadable:
    'Burl cannot write it again, because git cannot read the last commit or some of its folders.',
  OperationInProgress: (
    <>
      Burl does not write it again, because a merge or a similar operation is in progress and its conflicts
      were only in the index. In a terminal, <code className="font-mono">git read-tree HEAD</code> writes it
      without them. Git takes every conflict for resolved then, so look at each file before you go on.
    </>
  ),
  SparseCheckout: (
    <>
      Burl does not write it again, because this is a sparse checkout and the files that are left out would
      look deleted. In a terminal, run <code className="font-mono">git read-tree HEAD</code> and then{' '}
      <code className="font-mono">git sparse-checkout reapply</code>.
    </>
  ),
};

function IndexDamage({ index }: { index: IndexCondition }) {
  return index === 'Whole' ? null : (
    <p>The index, which holds what is staged, is damaged. {indexTexts[index]}</p>
  );
}

/** Whether a repair would do something: missing objects that nothing can bring back stay as they are. */
function hasWork({ index, objects }: RepairPlan): boolean {
  return index === 'Repairable' || objects.some((object) => object.source !== 'None' || !object.isMissing);
}

/** Where else to look for objects that nothing here can bring back. */
function LostAdvice({ objects, skippedFiles }: { objects: readonly BrokenObject[]; skippedFiles: number }) {
  const lenders = [
    ...new Set(objects.flatMap(({ borrowedFrom }) => (borrowedFrom === null ? [] : [borrowedFrom]))),
  ];
  return (
    <>
      {objects.some((object) => object.borrowedFrom === null && !object.isInDamagedPack) && (
        <p className="text-small text-muted">
          Nothing on this computer that Burl knows of has their content. If they were pushed,{' '}
          <code className="font-mono">git fetch --refetch</code> in a terminal downloads them again; another
          clone or a backup may have them too.
        </p>
      )}
      {skippedFiles > 0 && (
        <p className="text-small text-muted">
          Burl has not looked at {skippedFiles === 1 ? 'one' : skippedFiles.toLocaleString()} of your files,
          because it reads at most 100,000 files and 4 GB of them. If one of those has the content,{' '}
          <code className="font-mono">git hash-object -w &lt;file&gt;</code> in a terminal stores it after the
          repair.
        </p>
      )}
      {objects.some((object) => object.isInDamagedPack) && (
        <p className="text-small text-muted">
          Those in a pack are damaged there too, and git does not store them again as long as the pack has
          them, also when your files have the content. If they were pushed,{' '}
          <code className="font-mono">git fetch --refetch</code> downloads them again.
        </p>
      )}
      {lenders.map((directory) => (
        <p key={directory} className="text-small wrap-anywhere text-muted">
          The borrowed ones are damaged in <code className="font-mono select-text">{directory}</code>, which
          this repository uses too. Open the repository that it belongs to and repair that one.
        </p>
      ))}
    </>
  );
}

function Plan({ plan }: { plan: RepairPlan }) {
  const restorable = plan.objects.filter((object) => object.source !== 'None');
  const lost = plan.objects.filter((object) => object.source === 'None');
  return (
    <>
      <IndexDamage index={plan.index} />
      <BrokenObjectList title="Can be restored" objects={restorable} />
      <BrokenObjectList title="Cannot be restored" objects={lost} />
      {lost.length > 0 && (
        <>
          <LostAdvice objects={lost} skippedFiles={plan.skippedFiles} />
          {lost.some((object) => !object.isMissing) && (
            <p className="text-small text-muted">
              Burl moves what is left of them out of the repository. Git reports them as missing then, instead
              of taking them for stored.
            </p>
          )}
        </>
      )}
      <p className="text-small text-muted">
        Your files are not changed. Burl keeps a copy of every damaged file for a while.
      </p>
    </>
  );
}

function Result({ result }: { result: RepairResult }) {
  const lost = new Set(result.lost.map((object) => object.id));
  const others = result.left.objects.filter((object) => !lost.has(object.id));
  return (
    <>
      {result.isIndexRepaired && (
        <p>The index is written again. What was staged is not staged now. {indexLoss}</p>
      )}
      {result.problem === null && hasWork(result.left) ? (
        <p>What was restored leads to more that can be repaired.</p>
      ) : (
        <IndexDamage index={result.left.index} />
      )}
      <BrokenObjectList title="Restored" objects={result.restored} />
      <BrokenObjectList title="Not restored" objects={result.lost} />
      {result.lost.length > 0 && <LostAdvice objects={result.lost} skippedFiles={result.left.skippedFiles} />}
      <BrokenObjectList title="Found meanwhile" objects={others} />
      {result.problem !== null && (
        <>
          <p>Not everything could be done:</p>
          <pre className="max-h-[14vh] overflow-auto rounded-ui border border-border bg-bg p-2 font-mono text-small whitespace-pre-wrap">
            {result.problem}
          </pre>
        </>
      )}
      {result.copiesDirectory !== null && result.keptUntil !== null && (
        <p className="text-small wrap-anywhere text-muted">
          The damaged files are in <code className="font-mono select-text">{result.copiesDirectory}</code>{' '}
          until {dateFormat.format(new Date(result.keptUntil))}.
        </p>
      )}
    </>
  );
}

function titleOf(result: RepairResult | null): string {
  if (result === null) {
    return 'Repair the repository';
  }
  return result.lost.length === 0 && result.left.index === 'Whole' && result.left.objects.length === 0
    ? 'The repository is repaired'
    : 'Not everything could be repaired';
}

/**
 * Shows what is damaged in a repository and what can bring it back, repairs that when the user agrees, and says what
 * came of it.
 */
export function RepairDialog({ repoId, onClose }: { repoId: string; onClose: () => void }) {
  const [result, setResult] = useState<RepairResult | null>(null);
  const [last, setLast] = useLastRepair(repoId);
  const runner = useWriteRunner<'repair' | 'undo'>(repoId, 'repair');
  const closeButton = useRef<HTMLButtonElement>(null);
  const inspection = useQuery({
    queryKey: queryKeys.damage(repoId),
    queryFn: ({ signal }) => inspectDamage(repoId, signal),
    staleTime: Infinity,
    gcTime: 0,
  });
  const plan = inspection.isFetching ? undefined : inspection.data;
  const failure = runner.failure?.error ?? null;
  const isOutdated = failure instanceof ApiError && failure.kind === 'repair-outdated';
  const close = () => {
    runner.dismissFailure();
    onClose();
  };
  const lookAgain = () => {
    runner.dismissFailure();
    setResult(null);
    void inspection.refetch();
  };

  useEffect(() => {
    closeButton.current?.focus();
  }, []);

  const head = inspection.error instanceof ApiError ? inspection.error.problem : undefined;
  if (head?.choices !== undefined && head.repositoryPath !== undefined) {
    const { choices } = head;
    return (
      <HeadRepairDialog
        path={head.repositoryPath}
        choices={choices}
        onRepaired={async (id, target) => {
          if (!choices.isInTables) {
            setLast({ id, file: 'HEAD', target });
          }
          await inspection.refetch();
        }}
        onClose={close}
      />
    );
  }

  const canUndo = result?.isIndexRepaired === true && last !== null && last.id === result.id;
  const isDamaged = plan !== undefined && (plan.index !== 'Whole' || plan.objects.length > 0);
  const hasMore = result !== null && hasWork(result.left);
  return (
    <RepairContext value={null}>
      <Modal width="w-[720px]" labelledBy="repair-title" onDismiss={runner.pending ? undefined : close}>
        <h2 id="repair-title" className="font-semibold">
          {titleOf(result)}
        </h2>
        <div className="flex max-h-[60vh] flex-col gap-2 overflow-y-auto">
          {result !== null ? (
            <Result result={result} />
          ) : inspection.error !== null ? (
            <ErrorMessage error={inspection.error} />
          ) : plan === undefined ? (
            <p role="status" className="py-4 text-center text-muted">
              Looking for damaged files…
            </p>
          ) : isDamaged ? (
            <Plan plan={plan} />
          ) : (
            <p role="status">
              No damaged files were found. Burl has read the index and every object that is not in a pack: a
              power failure damages the files that were written last.
            </p>
          )}
          {(result !== null || (plan !== undefined && !isDamaged)) && <WholeCheck repoId={repoId} />}
        </div>
        {failure !== null && <ErrorMessage error={failure} />}
        <div className="mt-2 flex justify-end gap-2">
          {result === null && isDamaged && !isOutdated && (
            <button
              type="button"
              className={primaryClass}
              disabled={runner.pending || !hasWork(plan)}
              onClick={() => {
                runner.perform('repair', async () => {
                  const repaired = await repairRepository(repoId, plan);
                  if (repaired.isIndexRepaired && repaired.id !== null) {
                    setLast({ id: repaired.id, file: 'index' });
                  }
                  setResult(repaired);
                });
              }}
            >
              {runner.pending ? 'Repairing…' : 'Repair'}
            </button>
          )}
          {(isOutdated || hasMore) && (
            <button type="button" className={primaryClass} disabled={runner.pending} onClick={lookAgain}>
              Look again
            </button>
          )}
          {canUndo && (
            <button
              type="button"
              className={buttonClass}
              disabled={runner.pending}
              title="Bring the damaged index back"
              onClick={() => {
                runner.perform('undo', async () => {
                  await undoRepair(repoId, last.id);
                  setLast(null);
                  setResult(null);
                  await inspection.refetch();
                });
              }}
            >
              Undo
            </button>
          )}
          <button
            ref={closeButton}
            type="button"
            className={buttonClass}
            disabled={runner.pending}
            onClick={close}
          >
            {result === null && isDamaged ? 'Cancel' : 'Close'}
          </button>
        </div>
      </Modal>
      {runner.trustRequest !== null && (
        <WriteTrustDialog
          repoId={repoId}
          settings={runner.trustRequest.settings}
          onCancel={runner.dismissTrustRequest}
          onTrusted={() => {
            const { retry } = runner.trustRequest ?? { retry: () => undefined };
            runner.dismissTrustRequest();
            retry();
          }}
        />
      )}
    </RepairContext>
  );
}
