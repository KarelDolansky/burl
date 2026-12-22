import { describe, expect, it, vi } from 'vitest';
import { RepositoryStates } from './repositoryStates';

describe('RepositoryStates', () => {
  it('keeps the values of every repository apart', () => {
    const states = new RepositoryStates();
    states.of('a').set('question', 'Discard?');

    expect(states.of('a').get('question', '')).toBe('Discard?');
    expect(states.of('b').get('question', '')).toBe('');
  });

  it('tells its listeners about a change only', () => {
    const state = new RepositoryStates().of('a');
    const listener = vi.fn();
    const unsubscribe = state.subscribe(listener);

    state.set('pending', true);
    state.set('pending', true);
    expect(listener).toHaveBeenCalledOnce();

    unsubscribe();
    state.set('pending', false);
    expect(listener).toHaveBeenCalledOnce();
  });

  it('does not give a repository opened again what a write of the closed one reports', () => {
    const states = new RepositoryStates();
    const closed = states.of('a');
    states.forget('a');
    closed.set('failure', 'Rejected');

    expect(states.of('a').get('failure', '')).toBe('');
  });
});
