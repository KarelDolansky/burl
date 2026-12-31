import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { queryKeys } from '../api/queryKeys';
import { listRemotes, previewPush, type PushPreview } from '../api/remotes';
import { useRepositoryStatus } from '../app/useRepositoryStatus';
import { ChoiceDialog } from '../ui/ChoiceDialog';
import { ErrorMessage } from '../ui/ErrorMessage';
import { visibleText } from '../ui/visibleText';
import { commitCount } from './commitCount';
import { CommitLines } from './CommitLines';
import type { RemoteOperations, RemoteQuestion } from './useRemoteOperations';

type UpstreamMissingQuestion = Extract<RemoteQuestion, { kind: 'upstream-missing' }>;

function explainBranch({ state, branch }: PushPreview, remote: string): string {
  switch (state) {
    case 'Missing':
      return `At the last fetch, ${remote} had no branch of this name. The push creates it.`;
    case 'Behind':
      return `At the last fetch, the branch was on ${remote} already. The push adds your new commits to it.`;
    case 'Same':
      return `At the last fetch, the branch was on ${remote} already, with the same commits.`;
    case 'HasOthers':
      return `At the last fetch, the branch on ${remote} had commits that ${branch} does not have here. git refuses the push while it has them.`;
    default:
      return `Burl does not know whether ${remote} has a branch of this name, because it was not fetched yet. The push creates it, or adds your commits to it.`;
  }
}

function explainCommits({ state, commits }: PushPreview, remote: string): string {
  if (commits === null) {
    return `Burl cannot tell which commits ${remote} does not have.`;
  }
  const isNew = state === 'Missing' || state === 'Unknown';
  if (commits.count === 0) {
    return isNew
      ? `At the last fetch, ${remote} had all commits of the branch.`
      : 'There are no new commits.';
  }
  const count = commitCount(commits.count);
  switch (state) {
    case 'Unknown':
      return `${count}, unless ${remote} has them already:`;
    case 'Missing':
      return `${count} that ${remote} did not have:`;
    default:
      return `${count} that the branch there did not have:`;
  }
}

function Destination({
  preview,
  remote,
  hasUncommitted,
}: {
  preview: PushPreview;
  remote: string;
  hasUncommitted: boolean;
}) {
  const branch = visibleText(preview.branch);
  return (
    <>
      <dl className="grid grid-cols-[auto_minmax(0,1fr)] gap-x-3 gap-y-1">
        <dt className="text-muted">To</dt>
        <dd>
          <span className="font-semibold">{branch}</span> on {visibleText(remote)}
        </dd>
        <dt className="text-muted">{preview.addresses.length > 1 ? 'Addresses' : 'Address'}</dt>
        <dd className="font-mono text-small">
          {preview.addresses.map((address) => (
            <div key={address}>{visibleText(address)}</div>
          ))}
        </dd>
      </dl>
      <p>{visibleText(explainBranch(preview, remote))}</p>
      <p className="font-semibold">{visibleText(explainCommits(preview, remote))}</p>
      {preview.commits !== null && preview.commits.count > 0 && (
        <CommitLines commits={preview.commits} label="Commits to push" />
      )}
      {preview.state === 'Missing' && preview.commits !== null && (
        <p className="text-muted">
          A branch that was deleted on {visibleText(remote)} still counts here until it is pruned. git sends
          its commits too then.
        </p>
      )}
      {preview.fetchAddress !== null && (
        <p>
          Burl compared the branch with what was fetched from{' '}
          <span className="font-mono text-small">{visibleText(preview.fetchAddress)}</span>. If the address of
          the push is another repository, it can lack more commits.
        </p>
      )}
      {preview.sendsTags && (
        <p>
          git also sends all annotated tags in the history of the branch that {visibleText(remote)} does not
          have, because <code>push.followTags</code> is set.
        </p>
      )}
      {hasUncommitted && <p>Your uncommitted changes are not sent.</p>}
      <p className="text-muted">
        Nothing on {visibleText(remote)} is replaced or deleted. Afterwards your branch tracks the one there,
        so the next push and pull go to it.
      </p>
    </>
  );
}

/** Asks where a branch without an upstream of the same name goes, and shows what a push would send there. */
export function PushToRemoteDialog({
  repoId,
  question,
  remote,
}: {
  repoId: string;
  question: UpstreamMissingQuestion;
  remote: RemoteOperations;
}) {
  const { branch, upstream, hasMoved } = question;
  const hasUncommitted = (useRepositoryStatus(repoId).data?.entries.length ?? 0) > 0;
  const remotes = useQuery({
    queryKey: queryKeys.remotes(repoId),
    queryFn: ({ signal }) => listRemotes(repoId, signal),
  });
  const [chosen, setChosen] = useState(question.remote);
  const names = remotes.data?.map(({ name }) => name) ?? [];
  const selected = chosen ?? (names.includes('origin') ? 'origin' : (names[0] ?? null));
  const preview = useQuery({
    queryKey: queryKeys.pushPreview(repoId, branch, selected ?? ''),
    queryFn: ({ signal }) => previewPush(repoId, branch, selected ?? '', signal),
    enabled: selected !== null,
    // What is shown is what the user agrees to, so it is never from the last time that the dialog was open.
    gcTime: 0,
  });
  const error = remotes.error ?? preview.error;
  const shown = error === null ? preview.data : undefined;

  return (
    <ChoiceDialog
      title={`Push ${branch}`}
      choices={
        remotes.data !== undefined && names.length === 0
          ? []
          : [
              {
                label: 'Push',
                disabled: shown === undefined,
                onSelect: () => {
                  if (shown !== undefined) {
                    remote.push({ remote: selected, branch, commit: shown.commit, question });
                  }
                },
              },
            ]
      }
      onCancel={remote.dismissQuestion}
    >
      {hasMoved && (
        <p className="font-semibold">
          Nothing was pushed: the branch has changed since you looked at it. This is what the push sends now.
        </p>
      )}
      {upstream !== null && (
        <p>
          {visibleText(branch)} tracks {visibleText(upstream)}, which has another name. This push goes to a
          branch with the same name instead.
        </p>
      )}
      {remotes.data !== undefined && names.length === 0 && <p>This repository has no remotes.</p>}
      {names.length > 1 && (
        <label className="flex items-center gap-2">
          Remote
          <select
            className="h-7 min-w-0 rounded-ui border border-border bg-bg px-1"
            value={selected ?? ''}
            onChange={(event) => {
              setChosen(event.target.value);
            }}
          >
            {names.map((name) => (
              <option key={name} value={name}>
                {visibleText(name)}
              </option>
            ))}
          </select>
        </label>
      )}
      {error !== null && <ErrorMessage error={error} />}
      {shown !== undefined && selected !== null && (
        <Destination preview={shown} remote={selected} hasUncommitted={hasUncommitted} />
      )}
      {shown === undefined && error === null && names.length > 0 && (
        <p role="status" className="text-muted">
          Looking at what the push sends…
        </p>
      )}
    </ChoiceDialog>
  );
}
