import { describe, expect, it } from 'vitest';
import { navigationStep } from './navigation';

describe('navigationStep', () => {
  it('starts at the first change going down and the last going up', () => {
    expect(navigationStep(null, 3, 1, null)).toEqual({ kind: 'change', index: 0 });
    expect(navigationStep(null, 3, -1, null)).toEqual({ kind: 'change', index: 2 });
    expect(navigationStep(1, 3, 1, null)).toEqual({ kind: 'change', index: 2 });
  });

  it('hints before leaving the file and leaves on the second press', () => {
    expect(navigationStep(2, 3, 1, null)).toEqual({ kind: 'hint', direction: 1 });
    expect(navigationStep(2, 3, 1, 1)).toEqual({ kind: 'file', direction: 1 });
    expect(navigationStep(0, 3, -1, 1)).toEqual({ kind: 'hint', direction: -1 });
  });

  it('leaves a file without changes at once', () => {
    expect(navigationStep(null, 0, -1, null)).toEqual({ kind: 'file', direction: -1 });
  });
});
