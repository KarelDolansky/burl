import type { SkippedTab, TabEntry } from '../api/appState';
import { emptyLayout, nextGroupColor, type TabGroup, type TabLayout } from './tabGroups';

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

/** The longest view the server saves. */
const maxSavedViewLength = 16 * 1024;

/** The view to save for the next start: only its name when the query is too long, as for a history of many paths. */
export function savedTabView(view: string | undefined): string | null {
  if (view === undefined) {
    return null;
  }
  return view.length <= maxSavedViewLength ? view : view.replace(/\?.*/s, '');
}

const noSkipped: readonly SkippedTab[] = [];

/** Closed tabs kept for "Reopen closed tab", newest last. */
const maxClosedTabs = 20;

/** A tab closed in this window: where its repository is and the view it showed. */
export interface ClosedTab {
  path: string;
  view: string | undefined;
}

/**
 * The window's tab state that is not server data: the view each repository tab last showed, so switching tabs and
 * the next start return to it, the tab groups, the tabs of the last session that could not be restored, and why others
 * did not open.
 */
export class TabSession {
  private views = new Map<string, string>();
  private skippedTabs: readonly SkippedTab[] = noSkipped;
  private failures: readonly Error[] = [];
  private startupSettled = false;
  private restoring = false;
  private tabLayout: TabLayout = emptyLayout;
  private nextGroupNumber = 1;
  private closedTabs: readonly ClosedTab[] = [];
  private reopening: readonly ClosedTab[] = [];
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
    if (this.views.has(repoId)) {
      const next = new Map(this.views);
      next.delete(repoId);
      this.views = next;
    }
    this.setMembership(repoId, undefined);
    this.emit();
  }

  rememberClosed(tab: ClosedTab): void {
    this.closedTabs = [...this.closedTabs.slice(-(maxClosedTabs - 1)), tab];
  }

  /** The most recently closed tab, which is no longer remembered; undefined when none is left. */
  takeClosed(): ClosedTab | undefined {
    const tab = this.closedTabs.at(-1);
    this.closedTabs = this.closedTabs.slice(0, -1);
    return tab;
  }

  /** Asks for the most recently closed tab to be opened again; false when none is left. */
  reopenClosed(): boolean {
    const tab = this.takeClosed();
    if (tab === undefined) {
      return false;
    }
    this.reopening = [...this.reopening, tab];
    return true;
  }

  /** The tabs that are to be opened again, each only once. */
  takeReopening(): readonly ClosedTab[] {
    const tabs = this.reopening;
    this.reopening = [];
    return tabs;
  }

  layout = (): TabLayout => this.tabLayout;

  /** Puts the tab into a new group with the next free colour; returns the group's id. */
  createGroup(repoId: string): string {
    const group: TabGroup = {
      id: this.newGroupId(),
      name: '',
      color: nextGroupColor(this.tabLayout.groups),
      collapsed: false,
    };
    this.tabLayout = { ...this.tabLayout, groups: new Map(this.tabLayout.groups).set(group.id, group) };
    this.setMembership(repoId, group.id);
    this.emit();
    return group.id;
  }

  /** Puts tabs into the groups given, or into none; a group that is gone does not count. */
  regroup(members: readonly { repoId: string; groupId: string | undefined }[]): void {
    const groups = this.tabLayout.groups;
    for (const { repoId, groupId } of members) {
      this.setMembership(repoId, groupId !== undefined && groups.has(groupId) ? groupId : undefined);
    }
    this.emit();
  }

  removeFromGroup(repoId: string): void {
    this.setMembership(repoId, undefined);
    this.emit();
  }

  updateGroup(groupId: string, change: Partial<Omit<TabGroup, 'id'>>): void {
    const group = this.tabLayout.groups.get(groupId);
    if (group !== undefined) {
      this.tabLayout = {
        ...this.tabLayout,
        groups: new Map(this.tabLayout.groups).set(groupId, { ...group, ...change }),
      };
      this.emit();
    }
  }

  /** Dissolves the group; its tabs stay open. */
  ungroup(groupId: string): void {
    const membership = new Map([...this.tabLayout.membership].filter(([, id]) => id !== groupId));
    const groups = new Map(this.tabLayout.groups);
    groups.delete(groupId);
    this.tabLayout = { groups, membership };
    this.emit();
  }

  /** Gives tabs their saved views and groups. A tab that shows a view already keeps it. */
  restore(tabs: readonly TabEntry[], groups: readonly TabGroup[]): void {
    for (const { repoId, view } of tabs) {
      if (view !== null && !this.views.has(repoId)) {
        this.setView(repoId, view);
      }
    }
    this.restoreGroups(
      groups,
      tabs.flatMap(({ repoId, groupId }) => (groupId === null ? [] : [{ repoId, groupId }])),
    );
  }

  /** Adds restored groups that have tabs, and their tabs; a group already shown stays as it is and gets the tabs. */
  restoreGroups(groups: readonly TabGroup[], members: readonly { repoId: string; groupId: string }[]): void {
    const used = new Set(members.map((member) => member.groupId));
    const next = new Map(this.tabLayout.groups);
    for (const group of groups.filter((candidate) => used.has(candidate.id))) {
      if (!next.has(group.id)) {
        next.set(group.id, group);
      }
    }
    const membership = new Map(this.tabLayout.membership);
    for (const member of members) {
      if (next.has(member.groupId)) {
        membership.set(member.repoId, member.groupId);
      }
    }
    this.tabLayout = { groups: next, membership };
    this.emit();
  }

  skipped = (): readonly SkippedTab[] => this.skippedTabs;

  setSkipped(tabs: readonly SkippedTab[]): void {
    this.skippedTabs = tabs.length === 0 ? noSkipped : tabs;
    this.emit();
  }

  /** Why repositories did not open, where no page shows it; each until it is dismissed. */
  openFailures = (): readonly Error[] => this.failures;

  addOpenFailure(error: Error): void {
    this.failures = [...this.failures, error];
    this.emit();
  }

  dismissOpenFailure(error: Error): void {
    this.failures = this.failures.filter((other) => other !== error);
    this.emit();
  }

  /** Whether tabs of the last session are being opened: at the start of the window, also from slow drives and servers, or on request. */
  isRestoring = (): boolean => this.restoring;

  setRestoring(restoring: boolean): void {
    if (this.restoring !== restoring) {
      this.restoring = restoring;
      this.emit();
    }
  }

  /**
   * Whether the start of the window has opened what it was asked to, or the tabs of the last session that open at once;
   * tabs are saved from then on. The server saves those it still opens with them.
   */
  isStartupSettled = (): boolean => this.startupSettled;

  settleStartup(): void {
    if (!this.startupSettled) {
      this.startupSettled = true;
      this.emit();
    }
  }

  private newGroupId(): string {
    let id: string;
    do {
      id = `g${Date.now().toString(36)}-${String(this.nextGroupNumber++)}`;
    } while (this.tabLayout.groups.has(id));
    return id;
  }

  /** Moves the tab into a group or out of all; a group left without tabs is dropped. */
  private setMembership(repoId: string, groupId: string | undefined): void {
    const previous = this.tabLayout.membership.get(repoId);
    if (previous === groupId) {
      return;
    }
    const membership = new Map(this.tabLayout.membership);
    if (groupId === undefined) {
      membership.delete(repoId);
    } else {
      membership.set(repoId, groupId);
    }
    const groups = new Map(this.tabLayout.groups);
    if (previous !== undefined && ![...membership.values()].includes(previous)) {
      groups.delete(previous);
    }
    this.tabLayout = { groups, membership };
  }

  private emit(): void {
    this.listeners.forEach((listener) => {
      listener();
    });
  }
}
