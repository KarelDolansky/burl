import { describe, expect, it } from 'vitest';
import { applyReplacement, revertHunk } from './revert';

const revert = (
  hunk: { oldStart: number; oldCount: number; newStart: number; newCount: number },
  oldText: string,
  newText: string,
  eol = '\n',
) => applyReplacement(newText, revertHunk(hunk, oldText, newText, eol));

describe('revertHunk', () => {
  it('restores modified lines', () => {
    expect(revert({ oldStart: 2, oldCount: 1, newStart: 2, newCount: 2 }, 'a\nb\nc\n', 'a\nB\nB2\nc\n')).toBe(
      'a\nb\nc\n',
    );
  });

  it('removes added lines, also at the top of the file', () => {
    expect(revert({ oldStart: 0, oldCount: 0, newStart: 1, newCount: 1 }, 'a\nb\n', 'x\na\nb\n')).toBe(
      'a\nb\n',
    );
    expect(revert({ oldStart: 1, oldCount: 0, newStart: 2, newCount: 2 }, 'a\nb\n', 'a\nx\ny\nb\n')).toBe(
      'a\nb\n',
    );
  });

  it('puts deleted lines back, also at the end of the file', () => {
    expect(revert({ oldStart: 2, oldCount: 1, newStart: 1, newCount: 0 }, 'a\nb\nc\n', 'a\nc\n')).toBe(
      'a\nb\nc\n',
    );
    expect(revert({ oldStart: 3, oldCount: 2, newStart: 2, newCount: 0 }, 'a\nb\nc\nd\n', 'a\nb\n')).toBe(
      'a\nb\nc\nd\n',
    );
  });

  it('keeps a missing final line break apart from a present one', () => {
    expect(revert({ oldStart: 2, oldCount: 1, newStart: 2, newCount: 1 }, 'a\nb\n', 'a\nb')).toBe('a\nb\n');
    expect(revert({ oldStart: 2, oldCount: 1, newStart: 2, newCount: 1 }, 'a\nb', 'a\nb\n')).toBe('a\nb');
  });

  it('puts deleted lines back after a last line without a line break, which ignoring whitespace hides', () => {
    expect(revert({ oldStart: 3, oldCount: 1, newStart: 2, newCount: 0 }, 'a\nb\nc\n', 'a\nb')).toBe(
      'a\nb\nc\n',
    );
    expect(
      revert({ oldStart: 3, oldCount: 1, newStart: 2, newCount: 0 }, 'a\nb\nc\n', 'a\r\nb', '\r\n'),
    ).toBe('a\r\nb\r\nc\r\n');
  });

  it("writes the old side's line breaks in the new side's style", () => {
    expect(revert({ oldStart: 2, oldCount: 2, newStart: 2, newCount: 1 }, 'a\r\nb\r\nc\r\n', 'a\nx\n')).toBe(
      'a\nb\nc\n',
    );
    expect(
      revert({ oldStart: 1, oldCount: 1, newStart: 1, newCount: 1 }, 'a\nb\n', 'x\r\nb\r\n', '\r\n'),
    ).toBe('a\r\nb\r\n');
  });
});
