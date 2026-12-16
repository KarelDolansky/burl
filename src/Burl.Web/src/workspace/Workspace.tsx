import { useQuery } from '@tanstack/react-query';
import { Link, Outlet, useParams } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import { NavRail } from './NavRail';
import { StatusStrip } from './StatusStrip';

/** One repository tab: status strip, navigation rail and the active view. */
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

  return (
    <div className="flex min-h-0 flex-1 flex-col">
      <StatusStrip repoId={repoId} />
      <div className="flex min-h-0 flex-1">
        <NavRail repoId={repoId} />
        <Outlet />
      </div>
    </div>
  );
}
