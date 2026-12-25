import { useContext, useSyncExternalStore } from 'react';
import type { EditBuffer, EditBuffers } from './editBuffers';
import { EditBuffersContext } from './editBuffersContext';

export function useEditBuffers(): EditBuffers {
  const store = useContext(EditBuffersContext);
  if (store === null) {
    throw new Error('useEditBuffers needs an EditBuffersProvider.');
  }
  return store;
}

export function useEditBuffer(repoId: string, path: string): EditBuffer | undefined {
  const store = useEditBuffers();
  return useSyncExternalStore(store.subscribe, () => store.get(repoId, path));
}

/** Whether a save of the file is running. */
export function useIsSaving(repoId: string, path: string): boolean {
  const store = useEditBuffers();
  return useSyncExternalStore(store.subscribe, () => store.isSaving(repoId, path));
}

/** Paths of the repository with unsaved changes. */
export function useDirtyPaths(repoId: string): ReadonlySet<string> {
  const store = useEditBuffers();
  return useSyncExternalStore(store.subscribe, () => store.dirtyPaths(repoId));
}
