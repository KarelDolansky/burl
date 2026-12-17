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
