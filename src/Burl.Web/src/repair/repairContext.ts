import { createContext } from 'react';

/** Shows what is damaged in the repository of this tab; null outside a tab and in a repository Burl only reads. */
export const RepairContext = createContext<(() => void) | null>(null);
