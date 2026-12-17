import { useState, type ReactNode } from 'react';
import { TabSession } from './tabSession';
import { TabSessionContext } from './tabSessionContext';

/** Holds the tab state of the window. */
export function TabSessionProvider({ children, store }: { children: ReactNode; store?: TabSession }) {
  const [created] = useState(() => store ?? new TabSession());
  return <TabSessionContext value={created}>{children}</TabSessionContext>;
}
