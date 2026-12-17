import { describe, expect, it, vi } from 'vitest';
import { isTabView, tabViewOf, TabSession } from './tabSession';

describe('tab views', () => {
  it('accepts a view name with its query only', () => {
    expect(isTabView('changes')).toBe(true);
    expect(isTabView('changes?change=src%2Fa.ts&rev=HEAD')).toBe(true);
    expect(isTabView('')).toBe(false);
    expect(isTabView('../settings')).toBe(false);
    expect(isTabView('changes/../../x')).toBe(false);
    expect(isTabView('//example.com')).toBe(false);
  });

  it('reads the view of a repository route', () => {
    expect(tabViewOf('r1', '/repo/r1/changes', '?change=a')).toBe('changes?change=a');
    expect(tabViewOf('r1', '/repo/r2/changes', '')).toBeNull();
    expect(tabViewOf('r1', '/', '')).toBeNull();
  });
});

describe('TabSession', () => {
  it('remembers views per repository and notifies only on change', () => {
    const session = new TabSession();
    const listener = vi.fn();
    session.subscribe(listener);

    session.setView('r1', 'changes?change=a');
    session.setView('r1', 'changes?change=a');
    session.setView('r1', '../x');

    expect(session.view('r1')).toBe('changes?change=a');
    expect(listener).toHaveBeenCalledTimes(1);
    session.forget('r1');
    expect(session.view('r1')).toBeUndefined();
    expect(listener).toHaveBeenCalledTimes(2);
  });

  it('keeps the skipped tabs until they are dismissed and settles the start once', () => {
    const session = new TabSession();
    session.setSkipped([{ path: '/gone', reason: 'The folder no longer exists.' }]);
    expect(session.skipped()).toHaveLength(1);
    session.setSkipped([]);
    expect(session.skipped()).toHaveLength(0);

    expect(session.isStartupSettled()).toBe(false);
    session.settleStartup();
    expect(session.isStartupSettled()).toBe(true);
  });
});

describe('TabSession groups', () => {
  it('creates a group with the next free colour and adds tabs to it', () => {
    const session = new TabSession();

    const first = session.createGroup('r1');
    session.addToGroup('r2', first);
    const second = session.createGroup('r3');

    const layout = session.layout();
    expect(layout.membership.get('r1')).toBe(first);
    expect(layout.membership.get('r2')).toBe(first);
    expect(layout.groups.get(first)?.color).toBe(0);
    expect(layout.groups.get(second)?.color).toBe(1);
  });

  it('ignores a tab added to an unknown group', () => {
    const session = new TabSession();

    session.addToGroup('r1', 'missing');

    expect(session.layout().membership.size).toBe(0);
  });

  it('drops a group when its last tab leaves or closes', () => {
    const session = new TabSession();
    const id = session.createGroup('r1');
    session.addToGroup('r2', id);

    session.removeFromGroup('r1');
    expect(session.layout().groups.has(id)).toBe(true);
    session.forget('r2');

    expect(session.layout().groups.has(id)).toBe(false);
    expect(session.layout().membership.size).toBe(0);
  });

  it('moves a tab between groups and drops the group it left empty', () => {
    const session = new TabSession();
    const first = session.createGroup('r1');
    const second = session.createGroup('r2');

    session.addToGroup('r1', second);

    expect(session.layout().groups.has(first)).toBe(false);
    expect(session.layout().membership.get('r1')).toBe(second);
  });

  it('renames, recolours and collapses a group', () => {
    const session = new TabSession();
    const id = session.createGroup('r1');
    const before = session.layout();

    session.updateGroup(id, { name: 'Backend', color: 4, collapsed: true });

    expect(session.layout()).not.toBe(before);
    expect(session.layout().groups.get(id)).toEqual({ id, name: 'Backend', color: 4, collapsed: true });
  });

  it('ungroups and keeps the tabs out of any group', () => {
    const session = new TabSession();
    const id = session.createGroup('r1');
    session.addToGroup('r2', id);

    session.ungroup(id);

    expect(session.layout().groups.size).toBe(0);
    expect(session.layout().membership.size).toBe(0);
  });

  it('restores the groups that have tabs and gives a clashing group a new id', () => {
    const session = new TabSession();
    const existing = session.createGroup('r1');

    session.restoreGroups(
      [
        { id: existing, name: 'Restored', color: 3, collapsed: true },
        { id: 'unused', name: 'Unused', color: 5, collapsed: false },
      ],
      [
        { repoId: 'r2', groupId: existing },
        { repoId: 'r3', groupId: 'unknown' },
      ],
    );

    const layout = session.layout();
    const restoredId = layout.membership.get('r2');
    expect(restoredId).toBeDefined();
    expect(restoredId).not.toBe(existing);
    expect(layout.groups.get(restoredId ?? '')?.name).toBe('Restored');
    expect(layout.groups.get(existing)?.name).toBe('');
    expect(layout.membership.has('r3')).toBe(false);
    expect([...layout.groups.values()].map((group) => group.name).sort()).toEqual(['', 'Restored']);
  });
});
