import type { ReactNode } from 'react';
import type { StashEntry } from '../api/branches';
import { ApiError } from '../api/problem';
import { applyStash, dropStash, keepStash, pushStash } from '../api/stashWrites';
import { useRepositoryState } from '../app/useRepositoryState';
import { useWriteRunner } from '../app/useWriteRunner';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';
import { ChoiceDialog } from '../ui/ChoiceDialog';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import { StashDialog } from './StashDialog';

/** What to stash; `paths` null for all changes. */
interface StashedChanges {
  message: string;
  includeUntracked: boolean;
  paths: readonly string[] | null;
}

type StashQuestion =
  | { kind: 'push'; paths: readonly string[] | null; otherStaged: boolean }
  | { kind: 'filtered'; changes: StashedChanges; files: readonly string[] }
  | { kind: 'drop'; stash: StashEntry }
  | { kind: 'index-conflict'; stash: StashEntry; pop: boolean; output: string };

/**
 * Stash actions with their dialogs, for any view: save the local changes or those of some paths (with a message,
 * optionally with untracked files), apply or pop a stash (restoring what was staged, or without it when that cannot be done), and drop one
 * after asking. Changing the working tree first saves or drops unsaved edits. Render `dialogs` and `notice`;
 * `onDone` gets the focus back after a dialog closes. Views shown at the same time use different names.
 */
export function useStashActions(repoId: string, name: string, onDone: () => void = () => undefined) {
  const runner = useWriteRunner<'stash'>(repoId, name);
  const { perform } = runner;
  const workingTree = useWorkingTreeGuard(repoId, onDone);
  const [question, setQuestion] = useRepositoryState<StashQuestion | null>(repoId, `${name}.question`, null);
  const [notice, setNotice] = useRepositoryState<string | null>(repoId, `${name}.notice`, null);

  const closed = () => {
    setQuestion(null);
    onDone();
  };

  const push = (changes: StashedChanges, evenIfFiltered: boolean) => {
    workingTree.guard('Stash the changes', () => {
      perform('stash', async () => {
        setNotice(null);
        const { message, includeUntracked, paths } = changes;
        try {
          if (!(await pushStash(repoId, message, includeUntracked, paths, evenIfFiltered))) {
            setNotice('There are no local changes to stash.');
          }
        } catch (error) {
          if (error instanceof ApiError && error.kind === 'filtered-away') {
            setQuestion({ kind: 'filtered', changes, files: error.problem?.paths ?? [] });
            return;
          }
          throw error;
        }
      });
    });
  };

  const apply = (stash: StashEntry, pop: boolean, restoreIndex: boolean) => {
    workingTree.guard(pop ? `Pop ${stash.name}` : `Apply ${stash.name}`, () => {
      perform('stash', async () => {
        setNotice(null);
        try {
          const result = await applyStash(repoId, stash.commit.id, pop, restoreIndex);
          if (result.conflicts) {
            setNotice(
              pop
                ? `${stash.name} conflicts with your changes. Resolve the conflicts in Changes; the stash is kept.`
                : `${stash.name} conflicts with your changes. Resolve the conflicts in Changes.`,
            );
          }
        } catch (error) {
          if (error instanceof ApiError && error.kind === 'stash-index-conflict') {
            setQuestion({ kind: 'index-conflict', stash, pop, output: error.problem?.output ?? '' });
            return;
          }
          throw error;
        }
      });
    });
  };

  const dialogs: ReactNode = (
    <>
      {question?.kind === 'push' && (
        <StashDialog
          paths={question.paths}
          otherStaged={question.otherStaged}
          onCancel={closed}
          onSubmit={(message, includeUntracked) => {
            const { paths } = question;
            closed();
            push({ message, includeUntracked, paths }, false);
          }}
        />
      )}
      {question?.kind === 'filtered' && (
        <ConfirmDialog
          title="Some files would not come back whole"
          confirmLabel="Stash anyway"
          destructive
          onCancel={closed}
          onConfirm={() => {
            const { changes } = question;
            closed();
            push(changes, true);
          }}
        >
          <p>
            A filter in the configuration of git changes these files when git stores them, for example to
            leave out the results of a notebook or a password. The stash would bring them back without that.
          </p>
          <ul className="max-h-40 overflow-y-auto font-mono text-small">
            {question.files.map((file) => (
              <li key={file} className="truncate" title={file}>
                {file}
              </li>
            ))}
          </ul>
        </ConfirmDialog>
      )}
      {question?.kind === 'drop' && (
        <ConfirmDialog
          title={`Drop ${question.stash.name}?`}
          confirmLabel="Drop"
          destructive
          onCancel={closed}
          onConfirm={() => {
            const { stash } = question;
            closed();
            perform('stash', () => dropStash(repoId, stash.commit.id));
          }}
        >
          <p className="break-words">{question.stash.message}</p>
          <p className="text-small text-muted">
            Its commit {question.stash.commit.id.slice(0, 12)} stays in the repository until git cleans up
            unreachable objects.
          </p>
        </ConfirmDialog>
      )}
      {question?.kind === 'index-conflict' && (
        <ChoiceDialog
          title="Staged changes cannot be restored"
          choices={[
            {
              label: question.pop ? 'Pop without staging' : 'Apply without staging',
              onSelect: () => {
                const { stash, pop } = question;
                closed();
                apply(stash, pop, false);
              },
            },
          ]}
          onCancel={closed}
        >
          <p>
            What was staged in {question.stash.name} does not fit the current staged changes. Apply all its
            changes as unstaged changes instead?
          </p>
          {question.output !== '' && (
            <pre className="max-h-40 overflow-auto font-mono text-small whitespace-pre-wrap">
              {question.output}
            </pre>
          )}
        </ChoiceDialog>
      )}
      {workingTree.dialog}
      {runner.trustRequest !== null && (
        <WriteTrustDialog
          repoId={repoId}
          settings={runner.trustRequest.settings}
          onCancel={() => {
            runner.dismissTrustRequest();
            onDone();
          }}
          onTrusted={() => {
            const { retry } = runner.trustRequest ?? { retry: () => undefined };
            runner.dismissTrustRequest();
            retry();
            onDone();
          }}
        />
      )}
    </>
  );

  return {
    dialogs,
    pending: runner.pending,
    failure: runner.failure?.error ?? null,
    dismissFailure: runner.dismissFailure,
    /** A result to tell the user (nothing to stash, conflicts to resolve). */
    notice,
    dismissNotice: () => {
      setNotice(null);
    },
    /** Asks for a message and stashes the local changes. */
    stashChanges: () => {
      setQuestion({ kind: 'push', paths: null, otherStaged: false });
    },
    /** Asks for a message and stashes the changes of the paths; `otherStaged` tells that other files have staged changes. */
    stashPaths: (paths: readonly string[], otherStaged: boolean) => {
      setQuestion({ kind: 'push', paths, otherStaged });
    },
    apply: (stash: StashEntry) => {
      apply(stash, false, true);
    },
    pop: (stash: StashEntry) => {
      apply(stash, true, true);
    },
    /** Adds stashes that git does not list any more to its list again. */
    addToList: (stashes: readonly StashEntry[]) => {
      perform('stash', async () => {
        setNotice(null);
        for (const stash of stashes.toReversed()) {
          await keepStash(repoId, stash.commit.id);
        }
      });
    },
    /** Asks, then drops the stash. */
    drop: (stash: StashEntry) => {
      setQuestion({ kind: 'drop', stash });
    },
  };
}
