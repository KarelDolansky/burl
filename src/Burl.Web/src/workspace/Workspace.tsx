import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { Link, Outlet, useLocation, useParams } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { RepositoryAccessProvider } from '../app/RepositoryAccessProvider';
import { useRepositoryEvents } from '../app/useRepositoryEvents';
import { listRepositories, type RepositoryInfo } from '../api/repositories';
import { useRepositoryStatus } from '../app/useRepositoryStatus';
import { BranchSwitcher } from '../branches/BranchSwitcher';
import { GoToRevision } from '../history/GoToRevision';
import { QuickOpen } from '../quickOpen/QuickOpen';
import { RemoteButtons, RemotePanel } from '../remotes/RemoteControls';
import { useRemoteOperations } from '../remotes/useRemoteOperations';
import { OperationBanner } from '../operations/OperationBanner';
import { LostCommitsCommand } from '../branches/LostCommitsCommand';
import { DiscardedChangesCommand } from '../changes/DiscardedChangesCommand';
import { RepairNotice } from '../repair/RepairNotice';
import { RepairProvider } from '../repair/RepairProvider';
import { LeftStashNotice } from '../stashes/LeftStashNotice';
import { StashChangesCommand } from '../stashes/StashChangesCommand';
import { NavRail } from './NavRail';
import { SharedIndexNotice } from './SharedIndexNotice';
import { StatusStrip } from './StatusStrip';
import { TrustNotice } from './TrustNotice';
import { focusView, isFocusViewState } from './viewFocus';
import { WatchNotice } from './WatchNotice';

/**
 * One repository tab: status strip, navigation rail and the active view, kept current by live updates. Every
 * repository has its own components, so nothing a view holds passes to another tab.
 */
export function Workspace() {
  const { repoId = '' } = useParams();
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });

  if (repositories.data === undefined) {
    return null;
  }

  const repository = repositories.data.find((candidate) => candidate.id === repoId);
  if (repository === undefined) {
    return (
      <main className="flex flex-1 flex-col items-center justify-center gap-2 bg-bg">
        <p>This repository is not open.</p>
        <Link to="/" className="text-accent underline">
          Open a repository
        </Link>
      </main>
    );
  }

  return <OpenWorkspace key={repository.id} repository={repository} />;
}

function OpenWorkspace({ repository }: { repository: RepositoryInfo }) {
  const repoId = repository.id;
  const watchFailure = useRepositoryEvents(repoId);
  const remote = useRemoteOperations(repoId);
  const hasWorkingTree = repository.workingTree !== null;
  const writable = repository.remote === null;
  const canSwitch = writable && hasWorkingTree;
  const [switching, setSwitching] = useState(false);
  const status = useRepositoryStatus(repoId);
  const main = useRef<HTMLElement>(null);
  const location = useLocation();
  const takesFocus = isFocusViewState(location.state);
  useEffect(() => {
    if (takesFocus && main.current !== null) {
      focusView(main.current);
    }
  }, [location.key, takesFocus]);
  return (
    <RepositoryAccessProvider remote={repository.remote}>
      <RepairProvider repoId={repoId} available={writable}>
        <div className="flex min-h-0 flex-1 flex-col">
          <StatusStrip
            repoId={repoId}
            onSwitchBranch={
              canSwitch
                ? () => {
                    setSwitching(true);
                  }
                : undefined
            }
            actions={
              writable ? (
                <RemoteButtons repoId={repoId} remote={remote} hasWorkingTree={hasWorkingTree} />
              ) : (
                <ServerBadge server={repository.remote} />
              )
            }
          />
          {writable && <RemotePanel repoId={repoId} remote={remote} hasWorkingTree={hasWorkingTree} />}
          {canSwitch && (
            <BranchSwitcher
              repoId={repoId}
              headCommit={status.data?.branch.commit ?? null}
              open={switching}
              onOpen={() => {
                setSwitching(true);
              }}
              onClose={() => {
                setSwitching(false);
              }}
            />
          )}
          <OperationBanner repoId={repoId} />
          <LeftStashNotice repoId={repoId} />
          {writable && <RepairNotice repoId={repoId} />}
          {writable && <StashChangesCommand repoId={repoId} hasWorkingTree={hasWorkingTree} />}
          {writable && hasWorkingTree && <DiscardedChangesCommand repoId={repoId} />}
          <LostCommitsCommand repoId={repoId} writable={writable} hasWorkingTree={hasWorkingTree} />
          <TrustNotice repoId={repoId} trust={repository.trust} />
          {writable && hasWorkingTree && <SharedIndexNotice repoId={repoId} />}
          {watchFailure !== null && <WatchNotice failure={watchFailure} />}
          <div className="flex min-h-0 flex-1">
            <NavRail repoId={repoId} main={main} />
            <main ref={main} tabIndex={-1} className="flex min-h-0 min-w-0 flex-1 outline-none">
              <Outlet />
            </main>
          </div>
          <QuickOpen repoId={repoId} available={!repository.isBare} />
          <GoToRevision repoId={repoId} />
        </div>
      </RepairProvider>
    </RepositoryAccessProvider>
  );
}

/** Where the files of a repository opened over SSH are; Burl only reads it. */
function ServerBadge({ server }: { server: string | null }) {
  return (
    <span
      className="rounded-full border border-border bg-panel-2 px-2 text-small text-muted"
      title="Opened over SSH. Burl only reads repositories on servers."
    >
      on {server} · read-only
    </span>
  );
}
