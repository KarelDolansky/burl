import { useQuery } from '@tanstack/react-query';
import { Link, Outlet, useParams } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import { useRepositoryEvents } from '../app/useRepositoryEvents';
import { NavRail } from './NavRail';
import { StatusStrip } from './StatusStrip';
import { WatchNotice } from './WatchNotice';

/** One repository tab: status strip, navigation rail and the active view, kept current by live updates. */
export function Workspace() {
  const { repoId = '' } = useParams();
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });

  if (repositories.data === undefined) {
    return null;
  }

  if (!repositories.data.some((repository) => repository.id === repoId)) {
    return (
      <main className="flex flex-1 flex-col items-center justify-center gap-2 bg-bg">
        <p>This repository is not open.</p>
        <Link to="/" className="text-accent underline">
          Open a repository
        </Link>
      </main>
    );
  }

  return <OpenWorkspace repoId={repoId} />;
}

function OpenWorkspace({ repoId }: { repoId: string }) {
  const watchFailure = useRepositoryEvents(repoId);
  return (
    <div className="flex min-h-0 flex-1 flex-col">
      <StatusStrip repoId={repoId} />
      {watchFailure !== null && <WatchNotice failure={watchFailure} />}
      <div className="flex min-h-0 flex-1">
        <NavRail repoId={repoId} />
        <Outlet />
      </div>
    </div>
  );
}
