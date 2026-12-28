import { useContext } from 'react';
import { undoRepair } from '../api/repair';
import { useWriteRunner } from '../app/useWriteRunner';
import { DismissibleError } from '../ui/DismissibleError';
import { visibleText } from '../ui/visibleText';
import { useLastRepair, type LastRepair } from './lastRepair';
import { RepairContext } from './repairContext';

const buttonClass = 'shrink-0 rounded-ui border border-border bg-bg px-2 hover:bg-hover disabled:opacity-60';

function describe(last: LastRepair): string {
  if (last.file === 'index') {
    return 'The index was damaged and is written again. What was staged is not staged now.';
  }
  const { branch, commit } = last.target;
  return `HEAD was damaged and is written again. Checked out is ${branch === null ? `the commit ${(commit ?? '').slice(0, 7)}` : `the branch ${visibleText(branch)}`}. If many files look changed now, it was another one.`;
}

/** Says after a repair what is different now, and offers to take it back, until it is dismissed. */
export function RepairNotice({ repoId }: { repoId: string }) {
  const [last, setLast] = useLastRepair(repoId);
  const showDamage = useContext(RepairContext);
  const runner = useWriteRunner<'undo'>(repoId, 'repair-undo');

  return (
    <>
      {runner.failure !== null && (
        <DismissibleError error={runner.failure.error} onDismiss={runner.dismissFailure} />
      )}
      {last !== null && (
        <section
          aria-label="Repaired"
          className="flex shrink-0 items-start gap-2 border-b border-border bg-panel-2 px-pad py-1 text-small"
        >
          <p className="min-w-0 flex-1">{describe(last)}</p>
          <button
            type="button"
            className={buttonClass}
            disabled={runner.pending}
            onClick={() => {
              runner.perform('undo', async () => {
                await undoRepair(repoId, last.id);
                setLast(null);
                if (last.file === 'HEAD') {
                  showDamage?.();
                }
              });
            }}
          >
            {last.file === 'HEAD' ? 'Choose again…' : 'Undo'}
          </button>
          <button
            type="button"
            className={buttonClass}
            disabled={runner.pending}
            onClick={() => {
              setLast(null);
            }}
          >
            Dismiss
          </button>
        </section>
      )}
    </>
  );
}
