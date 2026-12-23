/**
 * Loaders of the views built on Monaco. The views are split out of the start bundle with `React.lazy`; the same
 * loaders warm the chunks once the app is idle, so the first diff does not wait for Monaco to be read and parsed.
 */
export const editorViews = {
  sideBySideDiff: () => import('../diff/SideBySideDiff'),
  unifiedDiff: () => import('../diff/UnifiedDiff'),
  mergeView: () => import('../edit/MergeView'),
  conflictView: () => import('../edit/ConflictView'),
  annotatedText: () => import('../files/AnnotatedText'),
  textPreview: () => import('../files/TextPreview'),
};

/**
 * Loads every editor view in the background. A failure is left to the view that needs the chunk: its lazy load
 * reports the same error where it is shown.
 */
export function preloadEditorViews(): void {
  for (const load of Object.values(editorViews)) {
    load().catch(() => undefined);
  }
}

/**
 * Runs `callback` when the browser is idle, after `timeoutMs` at the latest; a browser without idle callbacks runs it
 * as the next task. Returns a cancel function.
 */
export function whenIdle(callback: () => void, timeoutMs: number): () => void {
  if (typeof window.requestIdleCallback === 'function') {
    const handle = window.requestIdleCallback(callback, { timeout: timeoutMs });
    return () => {
      window.cancelIdleCallback(handle);
    };
  }
  const handle = window.setTimeout(callback, 0);
  return () => {
    window.clearTimeout(handle);
  };
}
