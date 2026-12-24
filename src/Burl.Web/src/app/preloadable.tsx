import { lazy, Suspense, useState, type ComponentType } from 'react';

export interface Preloadable<P> {
  View: ComponentType<P>;
  /** Loads the code ahead of the first use. */
  preload: () => Promise<void>;
}

/**
 * A view in a chunk of its own, with a note in its place while the chunk loads. A view whose chunk is loaded renders
 * at once: `React.lazy` shows the note on the first use even then, and React keeps a shown note for 300 ms.
 */
export function preloadable<P extends object>(load: () => Promise<ComponentType<P>>): Preloadable<P> {
  let loaded: ComponentType<P> | null = null;
  const loadView = async () => {
    loaded = await load();
    return { default: loaded };
  };
  const LazyView: ComponentType<P> = lazy(loadView);

  function View(props: P) {
    // Kept for the life of the element, so the view is not mounted again when its chunk arrives.
    const [Current] = useState(() => loaded ?? LazyView);
    return (
      <Suspense
        fallback={<div className="flex flex-1 items-center justify-center bg-bg text-muted">Loading…</div>}
      >
        <Current {...props} />
      </Suspense>
    );
  }

  return {
    View,
    preload: async () => {
      await loadView();
    },
  };
}
