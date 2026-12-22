import { useState, type ReactNode } from 'react';
import { RepositoryStates } from './repositoryStates';
import { RepositoryStatesContext } from './repositoryStatesContext';

/** Holds the per-repository state of the window. */
export function RepositoryStatesProvider({
  children,
  store,
}: {
  children: ReactNode;
  store?: RepositoryStates;
}) {
  const [created] = useState(() => store ?? new RepositoryStates());
  return <RepositoryStatesContext value={created}>{children}</RepositoryStatesContext>;
}
