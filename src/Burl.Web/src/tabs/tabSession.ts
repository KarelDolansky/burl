import type { SkippedTab } from '../api/appState';

const viewPattern = /^[a-z][a-z-]*(\?[^#]*)?$/;

/** Whether `view` is a route below `/repo/{id}/` that a tab may return to: a view name and its query. */
export function isTabView(view: string): boolean {
  return viewPattern.test(view);
}

/** The view of `pathname` + `search` below `/repo/{repoId}/`, or null for another route. */
export function tabViewOf(repoId: string, pathname: string, search: string): string | null {
  const prefix = `/repo/${repoId}/`;
  if (!pathname.startsWith(prefix)) {
    return null;
  }
  const view = `${pathname.slice(prefix.length)}${search}`;
  return isTabView(view) ? view : null;
}

const noSkipped: readonly SkippedTab[] = [];

/**
 * The window's tab state that is not server data: the view each repository tab last showed, so switching tabs and
 * the next start return to it, and the tabs of the last session that could not be restored.
 */
export class TabSession {
  private views = new Map<string, string>();
  private skippedTabs: readonly SkippedTab[] = noSkipped;
  private startupSettled = false;
  private readonly listeners = new Set<() => void>();

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  view(repoId: string): string | undefined {
    return this.views.get(repoId);
  }

  /** Every remembered view by repository id; replaced on change, so it works as a React snapshot. */
  allViews = (): ReadonlyMap<string, string> => this.views;

  setView(repoId: string, view: string): void {
    if (!isTabView(view) || this.views.get(repoId) === view) {
      return;
    }
    this.views = new Map(this.views).set(repoId, view);
    this.emit();
  }

  forget(repoId: string): void {
    if (!this.views.has(repoId)) {
      return;
    }
    const next = new Map(this.views);
    next.delete(repoId);
    this.views = next;
    this.emit();
  }

  skipped = (): readonly SkippedTab[] => this.skippedTabs;

  setSkipped(tabs: readonly SkippedTab[]): void {
    this.skippedTabs = tabs.length === 0 ? noSkipped : tabs;
    this.emit();
  }

  /** Whether the start of the window has opened what it was asked to, or the last session; tabs are saved from then on. */
  isStartupSettled = (): boolean => this.startupSettled;

  settleStartup(): void {
    if (!this.startupSettled) {
      this.startupSettled = true;
      this.emit();
    }
  }

  private emit(): void {
    this.listeners.forEach((listener) => {
      listener();
    });
  }
}
