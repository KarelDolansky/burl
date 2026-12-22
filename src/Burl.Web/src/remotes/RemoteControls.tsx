import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { queryKeys } from '../api/queryKeys';
import { listRemotes } from '../api/remotes';
import { fetchSummary } from '../api/repositories';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { useCommand } from '../keyboard/useCommand';
import { ChoiceDialog } from '../ui/ChoiceDialog';
import { DismissibleError } from '../ui/DismissibleError';
import type { RemoteOperation, useRemoteOperations } from './useRemoteOperations';

type RemoteOperations = ReturnType<typeof useRemoteOperations>;

const buttonClass = 'rounded-ui border border-border px-2 leading-4 hover:bg-hover disabled:text-muted';

const runningLabels: Record<RemoteOperation, string> = {
  fetch: 'Fetching',
  pull: 'Pulling',
  push: 'Pushing',
};

/** Fetch, pull and push buttons of the status strip; while one runs, git's progress and Cancel. */
export function RemoteButtons({
  repoId,
  remote,
  hasWorkingTree,
}: {
  repoId: string;
  remote: RemoteOperations;
  hasWorkingTree: boolean;
}) {
  const summary = useQuery({ queryKey: queryKeys.summary(repoId), queryFn: () => fetchSummary(repoId) });
  const branch = summary.data?.branch;

  if (remote.running !== null) {
    const { operation, progress } = remote.running;
    return (
      <span className="ml-auto flex min-w-0 items-center gap-2" role="status">
        <span className="truncate text-muted" title={progress?.text}>
          {runningLabels[operation]}…{' '}
          {progress !== null && (progress.percent !== null ? `${String(progress.percent)}% ` : '')}
          {progress?.text.split(':')[0]}
        </span>
        <button type="button" className={buttonClass} onClick={remote.cancel}>
          Cancel
        </button>
      </span>
    );
  }

  const onBranch = branch?.head !== null && branch?.head !== undefined;
  return (
    <span className="ml-auto flex items-center gap-1">
      <button type="button" className={buttonClass} disabled={remote.pending} onClick={remote.fetch}>
        Fetch
      </button>
      <button
        type="button"
        className={buttonClass}
        disabled={remote.pending || !hasWorkingTree || !onBranch || branch.upstream === null}
        title={branch?.upstream === null ? 'The branch has no upstream' : undefined}
        onClick={() => {
          remote.pull();
        }}
      >
        Pull{branch?.behind ? ` ↓${String(branch.behind)}` : ''}
      </button>
      <button
        type="button"
        className={buttonClass}
        disabled={remote.pending || !onBranch}
        onClick={() => {
          remote.push();
        }}
      >
        Push{branch?.ahead ? ` ↑${String(branch.ahead)}` : ''}
      </button>
    </span>
  );
}

/**
 * The failures, notices and questions of fetch, pull and push below the status strip, and their commands. A
 * question asks how to go on: merge or rebase diverged branches, which remote a new branch goes to, or what to do
 * about a rejected push.
 */
export function RemotePanel({
  repoId,
  remote,
  hasWorkingTree,
}: {
  repoId: string;
  remote: RemoteOperations;
  hasWorkingTree: boolean;
}) {
  useCommand('remote.fetch', remote.fetch, !remote.pending);
  useCommand(
    'remote.pull',
    () => {
      remote.pull();
    },
    !remote.pending && hasWorkingTree,
  );
  useCommand(
    'remote.push',
    () => {
      remote.push();
    },
    !remote.pending,
  );

  const { question } = remote;
  return (
    <>
      {remote.workingTreeDialog}
      {remote.failure !== null && (
        <DismissibleError error={remote.failure} onDismiss={remote.dismissFailure} />
      )}
      {remote.stoppedIn !== null && (
        <div role="status" className="flex items-center gap-2 border-b border-border bg-panel-2 p-pad">
          <span className="flex-1">
            The pull stopped with conflicts in the {remote.stoppedIn === 'Rebase' ? 'rebase' : 'merge'}.
            Resolve them in Changes, then commit or continue.
          </span>
          <button
            type="button"
            className="rounded-ui border border-border px-2 text-small hover:bg-hover"
            onClick={remote.dismissStoppedIn}
          >
            Dismiss
          </button>
        </div>
      )}
      {question?.kind === 'diverged' && (
        <ChoiceDialog
          title="Branches have diverged"
          choices={[
            {
              label: 'Merge',
              onSelect: () => {
                remote.pull('Merge');
              },
            },
            {
              label: 'Rebase',
              onSelect: () => {
                remote.pull('Rebase');
              },
            },
          ]}
          onCancel={remote.dismissQuestion}
        >
          <p>
            Your branch and its upstream both have new commits. Merge the upstream into your branch, or rebase
            your commits onto it.
          </p>
        </ChoiceDialog>
      )}
      {question?.kind === 'push-rejected' && (
        <ChoiceDialog
          title="Push rejected"
          choices={
            question.reason === 'stale-info'
              ? [{ label: 'Fetch', onSelect: remote.fetch }]
              : [
                  {
                    label: 'Pull',
                    onSelect: () => {
                      remote.pull();
                    },
                  },
                  {
                    label: 'Force push',
                    destructive: true,
                    onSelect: () => {
                      remote.push(null, true);
                    },
                  },
                ]
          }
          onCancel={remote.dismissQuestion}
        >
          <p>
            {question.reason === 'stale-info'
              ? 'The remote branch has moved since the last fetch. Fetch and look at it before forcing the push again.'
              : 'The remote branch has commits your branch does not have. Pull them first, or force the push to replace them; it is refused if the remote branch moved since the last fetch.'}
          </p>
          {question.output !== '' && (
            <pre className="max-h-40 overflow-auto font-mono text-small whitespace-pre-wrap">
              {question.output}
            </pre>
          )}
        </ChoiceDialog>
      )}
      {question?.kind === 'upstream-missing' && (
        <PushToRemoteDialog
          repoId={repoId}
          branch={question.branch}
          upstream={question.upstream}
          onPush={(name) => {
            remote.push(name);
          }}
          onCancel={remote.dismissQuestion}
        />
      )}
      {remote.trustRequest !== null && (
        <WriteTrustDialog
          repoId={repoId}
          settings={remote.trustRequest.settings}
          onCancel={remote.dismissTrustRequest}
          onTrusted={() => {
            const { retry } = remote.trustRequest ?? { retry: () => undefined };
            remote.dismissTrustRequest();
            retry();
          }}
        />
      )}
    </>
  );
}

function PushToRemoteDialog({
  repoId,
  branch,
  upstream,
  onPush,
  onCancel,
}: {
  repoId: string;
  branch: string;
  upstream: string | null;
  onPush: (remote: string) => void;
  onCancel: () => void;
}) {
  const remotes = useQuery({ queryKey: queryKeys.remotes(repoId), queryFn: () => listRemotes(repoId) });
  const [chosen, setChosen] = useState<string | null>(null);
  const names = remotes.data?.map((remote) => remote.name) ?? [];
  const selected = chosen ?? (names.includes('origin') ? 'origin' : (names[0] ?? null));

  return (
    <ChoiceDialog
      title={`Push ${branch}`}
      choices={
        selected === null
          ? []
          : [
              {
                label: 'Push and track',
                onSelect: () => {
                  onPush(selected);
                },
              },
            ]
      }
      onCancel={onCancel}
    >
      <p>
        {upstream === null
          ? `The branch ${branch} has no upstream yet.`
          : `The branch ${branch} tracks ${upstream}, which has another name.`}{' '}
        Push it under its own name and track it there.
      </p>
      {remotes.data !== undefined && names.length === 0 && <p>This repository has no remotes.</p>}
      {names.length > 0 && (
        <label className="flex items-center gap-2 text-small">
          Remote
          <select
            className="h-7 rounded-ui border border-border bg-bg px-1"
            value={selected ?? ''}
            onChange={(event) => {
              setChosen(event.target.value);
            }}
          >
            {remotes.data?.map((remote) => (
              <option key={remote.name} value={remote.name} title={remote.url}>
                {remote.name} ({remote.url})
              </option>
            ))}
          </select>
        </label>
      )}
    </ChoiceDialog>
  );
}
