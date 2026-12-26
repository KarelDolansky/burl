import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { queryKeys } from '../api/queryKeys';
import { listRemotes } from '../api/remotes';
import { useRepositoryStatus } from '../app/useRepositoryStatus';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { useCommand } from '../keyboard/useCommand';
import { ChoiceDialog } from '../ui/ChoiceDialog';
import { DismissibleError } from '../ui/DismissibleError';
import { FetchIcon, PullIcon, PushIcon } from '../ui/icons';
import type { RemoteOperation, useRemoteOperations } from './useRemoteOperations';

type RemoteOperations = ReturnType<typeof useRemoteOperations>;

const buttonClass =
  'flex h-5 items-center gap-1 rounded-ui border border-border px-2 hover:bg-hover disabled:text-muted disabled:hover:bg-transparent';

/** The number of commits a button would move. */
function CommitCount({ count }: { count: number }) {
  return (
    <span className="min-w-4 rounded-full bg-accent px-1 text-center leading-4 font-semibold text-accent-text">
      {count}
    </span>
  );
}

function commits(count: number): string {
  return `${String(count)} ${count === 1 ? 'commit' : 'commits'}`;
}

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
  const status = useRepositoryStatus(repoId);
  const branch = status.data?.branch;

  if (remote.running !== null) {
    const { operation, progress, cancel } = remote.running;
    return (
      <span className="ml-auto flex min-w-0 items-center gap-2" role="status">
        <span className="truncate text-muted" title={progress?.text}>
          {runningLabels[operation]}…{' '}
          {progress !== null && (progress.percent !== null ? `${String(progress.percent)}% ` : '')}
          {progress?.text.split(':')[0]}
        </span>
        {progress?.canCancel !== false && (
          <button type="button" className={buttonClass} onClick={cancel}>
            Cancel
          </button>
        )}
      </span>
    );
  }

  const onBranch = branch?.head !== null && branch?.head !== undefined;
  const ahead = branch?.ahead ?? 0;
  const behind = branch?.behind ?? 0;
  return (
    <span className="ml-auto flex items-center gap-1">
      <button type="button" className={buttonClass} disabled={remote.pending} onClick={remote.fetch}>
        <FetchIcon size={12} />
        Fetch
      </button>
      <button
        type="button"
        className={buttonClass}
        disabled={remote.pending || !hasWorkingTree || !onBranch || branch.upstream === null}
        title={
          branch?.upstream === null
            ? 'The branch has no upstream'
            : behind > 0
              ? `${commits(behind)} to pull`
              : undefined
        }
        onClick={() => {
          remote.pull();
        }}
      >
        <PullIcon size={12} />
        Pull {behind > 0 && <CommitCount count={behind} />}
      </button>
      <button
        type="button"
        className={buttonClass}
        disabled={remote.pending || !onBranch}
        title={ahead > 0 ? `${commits(ahead)} to push` : undefined}
        onClick={() => {
          remote.push();
        }}
      >
        <PushIcon size={12} />
        Push {ahead > 0 && <CommitCount count={ahead} />}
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
      {question?.kind === 'diverged' && (
        <ChoiceDialog
          title="Branches have diverged"
          choices={[
            {
              label: 'Merge',
              onSelect: () => {
                remote.pull({ mode: 'Merge', branch: question.branch });
              },
            },
            {
              label: 'Rebase',
              onSelect: () => {
                remote.pull({ mode: 'Rebase', branch: question.branch });
              },
            },
          ]}
          onCancel={remote.dismissQuestion}
        >
          <p>
            {question.branch} and its upstream both have new commits. Merge the upstream into the branch, or
            rebase your commits onto it.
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
                      remote.pull({ branch: question.branch });
                    },
                  },
                  {
                    label: 'Force push',
                    destructive: true,
                    onSelect: () => {
                      remote.push({
                        remote: question.remote,
                        forceWithLease: true,
                        branch: question.branch,
                      });
                    },
                  },
                ]
          }
          onCancel={remote.dismissQuestion}
        >
          <p>
            {question.reason === 'stale-info'
              ? `The remote branch of ${question.branch} has moved since the last fetch. Fetch and look at it before forcing the push again.`
              : `The remote branch has commits ${question.branch} does not have. Pull them first, or force the push to replace them; it is refused if the remote branch moved since the last fetch.`}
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
            remote.push({ remote: name, branch: question.branch });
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
  const remotes = useQuery({
    queryKey: queryKeys.remotes(repoId),
    queryFn: ({ signal }) => listRemotes(repoId, signal),
  });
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
