import { preloadable } from './preloadable';

/**
 * The views built on Monaco. They are split out of the start bundle; their chunks are loaded once the app is idle, so
 * the first diff does not wait for Monaco to be read and parsed.
 */
export const editorViews = {
  sideBySideDiff: preloadable(() => import('../diff/SideBySideDiff').then((module) => module.SideBySideDiff)),
  unifiedDiff: preloadable(() => import('../diff/UnifiedDiff').then((module) => module.UnifiedDiff)),
  mergeView: preloadable(() => import('../edit/MergeView').then((module) => module.MergeView)),
  conflictView: preloadable(() => import('../edit/ConflictView').then((module) => module.ConflictView)),
  annotatedText: preloadable(() => import('../files/AnnotatedText').then((module) => module.AnnotatedText)),
  textPreview: preloadable(() => import('../files/TextPreview').then((module) => module.TextPreview)),
};

/**
 * Loads every editor view in the background. A failure is left to the view that needs the chunk: its lazy load
 * reports the same error where it is shown.
 */
export function preloadEditorViews(): void {
  for (const view of Object.values(editorViews)) {
    view.preload().catch(() => undefined);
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
