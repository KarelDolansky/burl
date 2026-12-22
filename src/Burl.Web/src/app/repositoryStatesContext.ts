import { createContext } from 'react';
import type { RepositoryStates } from './repositoryStates';

export const RepositoryStatesContext = createContext<RepositoryStates | null>(null);
