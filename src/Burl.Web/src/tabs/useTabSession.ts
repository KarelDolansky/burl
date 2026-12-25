import { useContext, useSyncExternalStore } from 'react';
import type { SkippedTab } from '../api/appState';
import type { TabLayout } from './tabGroups';
import type { TabSession } from './tabSession';
import { TabSessionContext } from './tabSessionContext';

export function useTabSession(): TabSession {
  const store = useContext(TabSessionContext);
  if (store === null) {
    throw new Error('useTabSession needs a TabSessionProvider.');
  }
  return store;
}

export function useTabViews(): ReadonlyMap<string, string> {
  const store = useTabSession();
  return useSyncExternalStore(store.subscribe, store.allViews);
}

export function useSkippedTabs(): readonly SkippedTab[] {
  const store = useTabSession();
  return useSyncExternalStore(store.subscribe, store.skipped);
}

export function useOpenFailures(): readonly Error[] {
  const store = useTabSession();
  return useSyncExternalStore(store.subscribe, store.openFailures);
}

export function useStartupSettled(): boolean {
  const store = useTabSession();
  return useSyncExternalStore(store.subscribe, store.isStartupSettled);
}

export function useIsRestoringTabs(): boolean {
  const store = useTabSession();
  return useSyncExternalStore(store.subscribe, store.isRestoring);
}

export function useTabLayout(): TabLayout {
  const store = useTabSession();
  return useSyncExternalStore(store.subscribe, store.layout);
}
