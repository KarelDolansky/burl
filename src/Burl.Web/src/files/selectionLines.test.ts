import { describe, expect, it } from 'vitest';
import { selectionLines } from './selectionLines';

describe('selectionLines', () => {
  it('takes the line of an empty selection', () => {
    expect(selectionLines({ startLineNumber: 4, endLineNumber: 4, endColumn: 7 })).toEqual({
      start: 4,
      end: 4,
    });
  });

  it('leaves out a last line the selection only touches at its start', () => {
    expect(selectionLines({ startLineNumber: 2, endLineNumber: 5, endColumn: 1 })).toEqual({
      start: 2,
      end: 4,
    });
    expect(selectionLines({ startLineNumber: 2, endLineNumber: 5, endColumn: 3 })).toEqual({
      start: 2,
      end: 5,
    });
  });
});
