import { useQuery } from '@tanstack/react-query';
import { Link, Outlet, useParams } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { useRepositoryEvents } from '../app/useRepositoryEvents';
import { listRepositories, type RepositoryInfo } from '../api/repositories';
import { GoToRevision } from '../history/GoToRevision';
import { QuickOpen } from '../quickOpen/QuickOpen';
import { RemoteButtons, RemotePanel } from '../remotes/RemoteControls';
import { useRemoteOperations } from '../remotes/useRemoteOperations';
import { OperationBanner } from '../operations/OperationBanner';
import { StashChangesCommand } from '../stashes/StashChangesCommand';
import { NavRail } from './NavRail';
import { StatusStrip } from './StatusStrip';
import { TrustNotice } from './TrustNotice';
import { WatchNotice } from './WatchNotice';

/** One repository tab: status strip, navigation rail and the active view, kept current by live updates. */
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

  return <OpenWorkspace repository={repository} />;
}

function OpenWorkspace({ repository }: { repository: RepositoryInfo }) {
  const repoId = repository.id;
  const watchFailure = useRepositoryEvents(repoId);
  const remote = useRemoteOperations(repoId);
  const hasWorkingTree = repository.workingTree !== null;
  return (
    <div className="flex min-h-0 flex-1 flex-col">
      <StatusStrip
        repoId={repoId}
        actions={<RemoteButtons repoId={repoId} remote={remote} hasWorkingTree={hasWorkingTree} />}
      />
      <RemotePanel repoId={repoId} remote={remote} hasWorkingTree={hasWorkingTree} />
      <OperationBanner key={`operation-${repoId}`} repoId={repoId} />
      <StashChangesCommand key={`stash-${repoId}`} repoId={repoId} hasWorkingTree={hasWorkingTree} />
      <TrustNotice key={repoId} repoId={repoId} trust={repository.trust} />
      {watchFailure !== null && <WatchNotice failure={watchFailure} />}
      <div className="flex min-h-0 flex-1">
        <NavRail repoId={repoId} />
        <Outlet />
      </div>
      <QuickOpen key={repoId} repoId={repoId} available={!repository.isBare} />
      <GoToRevision key={`go-to-${repoId}`} repoId={repoId} />
    </div>
  );
}
