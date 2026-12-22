import { describe, expect, it } from 'vitest';
import { editorLine, navigationStep, shownIndex } from './navigation';

describe('shownIndex', () => {
  it('stays among the changes that are left', () => {
    expect(shownIndex(2, 2)).toBe(1);
    expect(shownIndex(1, 2)).toBe(1);
    expect(shownIndex(0, 0)).toBeNull();
    expect(shownIndex(null, 2)).toBeNull();
  });
});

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

describe('editorLine', () => {
  const hunks = [
    { oldStart: 3, oldCount: 1, newStart: 3, newCount: 2 },
    { oldStart: 10, oldCount: 2, newStart: 0, newCount: 0 },
  ];

  it('is the new-side start of the current change, else of the first one', () => {
    expect(editorLine(hunks, 0)).toBe(3);
    expect(editorLine(hunks, null)).toBe(3);
  });

  it('is never before the first line', () => {
    expect(editorLine(hunks, 1)).toBe(1);
    expect(editorLine([], null)).toBe(1);
  });
});
