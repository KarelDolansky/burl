import { useMemo, type ReactNode } from 'react';
import { accessOf, RepositoryAccessContext } from './repositoryAccess';

/** Provides the access of a repository to the views of its tab. */
export function RepositoryAccessProvider({
  remote,
  children,
}: {
  remote: string | null;
  children: ReactNode;
}) {
  const access = useMemo(() => accessOf({ remote }), [remote]);
  return <RepositoryAccessContext value={access}>{children}</RepositoryAccessContext>;
}
