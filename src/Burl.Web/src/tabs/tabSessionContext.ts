import { createContext } from 'react';
import type { TabSession } from './tabSession';

export const TabSessionContext = createContext<TabSession | null>(null);
