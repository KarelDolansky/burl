import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { hunkRanges, type Hunk } from '../diff/hunks';
import { applyReplacement } from '../diff/revert';
import { splitLines } from '../diff/unified';
import {
  conflictAt,
  conflictFrom,
  mergeHunks,
  parseConflicts,
  resolveConflict,
  withSideTaken,
  type ConflictChoice,
  type ConflictSideName,
} from './conflicts';

let directory: string;

beforeEach(() => {
  directory = mkdtempSync(join(tmpdir(), 'burl-conflicts-'));
});

afterEach(() => {
  rmSync(directory, { recursive: true });
});

function write(name: string, text: string): string {
  const path = join(directory, name);
  writeFileSync(path, text);
  return path;
}

/** The file with conflict markers that git makes of two versions and their ancestor. */
function merge(head: string, ancestor: string, incoming: string, ...options: string[]): string {
  const files = [write('head', head), write('ancestor', ancestor), write('incoming', incoming)];
  const result = spawnSync(
    'git',
    ['merge-file', '-p', '-L', 'HEAD', '-L', 'ancestor', '-L', 'topic', ...options, ...files],
    { encoding: 'utf8' },
  );
  expect(result.status).toBeGreaterThanOrEqual(0);
  expect(result.status).toBeLessThan(128);
  return result.stdout;
}

function diff(old: string, current: string): Hunk[] {
  const { stdout } = spawnSync(
    'git',
    ['diff', '--no-index', '--no-ext-diff', '--no-textconv', '-U0', write('old', old), write('new', current)],
    { encoding: 'utf8' },
  );
  return [...stdout.matchAll(/^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@/gm)].map((match) => ({
    oldStart: Number(match[1]),
    oldCount: Number(match[2] ?? 1),
    newStart: Number(match[3]),
    newCount: Number(match[4] ?? 1),
  }));
}

/** The hunks between a side and the file, after checking that the lines outside them are the same on both sides. */
function checkedHunks(sideText: string, file: string, side: ConflictSideName) {
  const conflicts = parseConflicts(file);
  const merged = mergeHunks(
    diff(sideText, withSideTaken(file, conflicts, side, { head: sideText, incoming: sideText })),
    conflicts,
    side,
  );
  const oldLines = splitLines(sideText);
  const newLines = splitLines(file);
  let oldNext = 1;
  let newNext = 1;
  for (const range of [
    ...merged.map(({ hunk }) => hunkRanges(hunk)),
    {
      oldStart: oldLines.length + 1,
      oldEnd: oldLines.length + 1,
      newStart: newLines.length + 1,
      newEnd: newLines.length + 1,
    },
  ]) {
    expect(oldLines.slice(oldNext - 1, range.oldStart - 1)).toEqual(
      newLines.slice(newNext - 1, range.newStart - 1),
    );
    oldNext = range.oldEnd;
    newNext = range.newEnd;
  }
  return merged;
}

const numbered = (change: Record<number, string>) =>
  Array.from({ length: 30 }, (_, index) => change[index + 1] ?? `line ${String(index + 1)}\n`).join('');

const ancestor = numbered({});
const head = numbered({ 2: 'head only\n', 10: 'ten of head\nand more\n', 20: '', 29: 'head end\n' });
const incoming = numbered({ 5: '', 10: 'ten of topic\n', 20: 'twenty of topic\n', 25: 'topic only\nnew\n' });

describe('parseConflicts', () => {
  it('finds markers that conflict-marker-size made longer, and takes shorter ones for text', () => {
    const file = merge(
      'Title of head\n=======\nhead\n',
      'Title\n=======\nold\n',
      'Title of topic\n=======\ntopic\n',
      '--marker-size=10',
    );
    expect(file).toContain('<<<<<<<<<< HEAD\n');

    const conflicts = parseConflicts(file);

    expect(conflicts.map(({ headLabel, incomingLabel }) => [headLabel, incomingLabel])).toEqual(
      conflicts.map(() => ['HEAD', 'topic']),
    );
    const versions = { head: 'Title of head\n=======\nhead\n', incoming: 'Title of topic\n=======\ntopic\n' };
    expect(withSideTaken(file, conflicts, 'head', versions)).toBe(versions.head);
    expect(withSideTaken(file, conflicts, 'incoming', versions)).toBe(versions.incoming);
  });

  it('does not take the longer markers of a nested conflict in the ancestor for a conflict', () => {
    const nested = '<<<<<<<<< one\na\n=========\nb\n>>>>>>>>> two\n';
    const file = merge('head\n', nested, 'topic\n', '--diff3');

    const conflicts = parseConflicts(file);

    expect(conflicts).toHaveLength(1);
    const versions = { head: 'head\n', incoming: 'topic\n' };
    expect(withSideTaken(file, conflicts, 'head', versions)).toBe('head\n');
    expect(withSideTaken(file, conflicts, 'incoming', versions)).toBe('topic\n');
  });

  it('finds the blocks and the lines of each side', () => {
    const file = merge(head, ancestor, incoming);
    const lines = splitLines(file);
    const conflicts = parseConflicts(file);

    expect(conflicts).toHaveLength(2);
    const [first, second] = conflicts;
    expect(first).toMatchObject({ headLabel: 'HEAD', incomingLabel: 'topic' });
    expect(lines.slice((first?.head.start ?? 0) - 1, (first?.head.end ?? 0) - 1)).toEqual([
      'ten of head',
      'and more',
    ]);
    expect(lines.slice((first?.incoming.start ?? 0) - 1, (first?.incoming.end ?? 0) - 1)).toEqual([
      'ten of topic',
    ]);
    expect(second?.head.start).toBe(second?.head.end);
    expect(lines[(second?.block.start ?? 0) - 1]).toBe('<<<<<<< HEAD');
    expect(lines[(second?.block.end ?? 0) - 2]).toBe('>>>>>>> topic');
  });

  it.each(['--diff3', '--zdiff3'])('leaves the common ancestor of %s out of both sides', (style) => {
    const file = merge(head, ancestor, incoming, style);
    expect(file).toContain('||||||| ancestor');

    const conflicts = parseConflicts(file);
    expect(conflicts).toHaveLength(2);
    const versions = { head, incoming };
    expect(withSideTaken(file, conflicts, 'head', versions)).toBe(merge(head, ancestor, incoming, '--ours'));
    expect(withSideTaken(file, conflicts, 'incoming', versions)).toBe(
      merge(head, ancestor, incoming, '--theirs'),
    );
  });

  it('reads files with CRLF line breaks', () => {
    const crlf = (text: string) => text.replaceAll('\n', '\r\n');
    const file = merge(crlf(head), crlf(ancestor), crlf(incoming));
    const conflicts = parseConflicts(file);
    expect(conflicts).toHaveLength(2);
    expect(withSideTaken(file, conflicts, 'head', { head: crlf(head), incoming: crlf(incoming) })).toBe(
      merge(crlf(head), crlf(ancestor), crlf(incoming), '--ours'),
    );
  });

  it('takes a block whose markers are being edited as text', () => {
    const file = merge(head, ancestor, incoming);
    expect(parseConflicts(file.replace('>>>>>>> topic', ''))).toHaveLength(1);
    expect(parseConflicts(file.replace('=======\n', ''))).toHaveLength(1);
    expect(parseConflicts('a\n=======\nb\n>>>>>>> topic\n')).toEqual([]);
  });
});

describe('moving through the conflicts', () => {
  const conflicts = parseConflicts(
    'a\n<<<<<<< HEAD\nb\n=======\nc\n>>>>>>> topic\nd\n<<<<<<< HEAD\ne\n=======\nf\n>>>>>>> topic\ng\n',
  );

  it('acts on the conflict around the cursor, else on the next one, else on the last one', () => {
    expect([1, 2, 6, 7, 12, 13].map((line) => conflictAt(conflicts, line))).toEqual([0, 0, 0, 1, 1, 1]);
    expect(conflictAt([], 1)).toBeNull();
  });

  it('goes to the conflicts after and before the cursor', () => {
    expect([1, 2, 7, 8, 13].map((line) => conflictFrom(conflicts, line, 1))).toEqual([0, 1, 1, null, null]);
    expect([1, 2, 7, 8, 13].map((line) => conflictFrom(conflicts, line, -1))).toEqual([null, null, 0, 0, 1]);
  });
});

describe('resolveConflict', () => {
  it('resolves one conflict after another as git does with both sides', () => {
    let file = merge(head, ancestor, incoming);
    for (let [conflict] = parseConflicts(file); conflict !== undefined; [conflict] = parseConflicts(file)) {
      file = applyReplacement(file, resolveConflict(file, conflict, 'both', { head, incoming }));
    }
    expect(file).toBe(merge(head, ancestor, incoming, '--union'));
  });

  it.each([
    ['a\nhead', 'a\n', 'a\ntopic'],
    ['a\nhead\n', 'a\nb', 'a\ntopic'],
    ['a\nhead', 'a\nb\n', 'a\ntopic\n'],
    ['a\n', 'a\nb', 'a\ntopic'],
    ['a\r\nhead', 'a\r\nb', 'a\r\ntopic\r\nmore'],
  ])('leaves the end of the file as the versions %j, %j and %j have it', (ours, old, theirs) => {
    const versions = { head: ours, incoming: theirs };
    const file = merge(ours, old, theirs);
    const [conflict, ...others] = parseConflicts(file);
    if (conflict === undefined) {
      throw new Error('git left no conflict.');
    }
    expect(others).toEqual([]);
    const taken = (choice: ConflictChoice) =>
      applyReplacement(file, resolveConflict(file, conflict, choice, versions));

    expect(taken('head')).toBe(merge(ours, old, theirs, '--ours'));
    expect(taken('incoming')).toBe(merge(ours, old, theirs, '--theirs'));
    expect(taken('both')).toBe(merge(ours, old, theirs, '--union'));
  });

  it('keeps the line break of a conflict that is not the end of the file', () => {
    const file = '<<<<<<< HEAD\na\n=======\nb\n>>>>>>> topic\nend';
    const conflicts = parseConflicts(file);
    expect(withSideTaken(file, conflicts, 'head', { head: 'a\nend', incoming: 'b\nend' })).toBe('a\nend');
  });
});

describe('mergeHunks', () => {
  it.each(['head', 'incoming'] as const)('aligns %s with the file and its conflicts', (side) => {
    const file = merge(head, ancestor, incoming);
    const merged = checkedHunks(side === 'head' ? head : incoming, file, side);

    expect(merged.filter(({ conflict }) => conflict !== null).map(({ conflict }) => conflict)).toEqual([
      0, 1,
    ]);
    expect(merged).toHaveLength(4);
  });

  it('makes an edit beside a conflict a part of it', () => {
    const file = merge(head, ancestor, incoming)
      .replace('>>>>>>> topic\nline 11\n', '>>>>>>> topic\nedited 11\n')
      .replace('line 9\n<<<<<<< HEAD', '<<<<<<< HEAD');
    const merged = checkedHunks(head, file, 'head');
    const [conflict] = parseConflicts(file);

    const first = merged.find((candidate) => candidate.conflict === 0);
    expect(first?.hunk.newStart).toBe(conflict?.block.start);
    expect(first?.hunk.newCount).toBe((conflict?.block.end ?? 0) - (conflict?.block.start ?? 0) + 1);
    expect(merged).toHaveLength(4);
  });

  it('keeps conflicts with nothing between them apart', () => {
    const file = [
      '<<<<<<< HEAD\na\n=======\nb\n>>>>>>> topic\n',
      '<<<<<<< HEAD\nc\n=======\nd\n>>>>>>> topic\n',
      'end\n',
    ].join('');
    expect(checkedHunks('x\ny\nend\n', file, 'head').map(({ conflict }) => conflict)).toEqual([0, 1]);
    expect(checkedHunks('a\nc\nend\n', file, 'head').map(({ hunk }) => hunk)).toEqual([
      { oldStart: 1, oldCount: 1, newStart: 1, newCount: 5 },
      { oldStart: 2, oldCount: 1, newStart: 6, newCount: 5 },
    ]);
  });

  it('is the diff itself once no conflict is left', () => {
    const resolved = merge(head, ancestor, incoming, '--ours');
    expect(checkedHunks(head, resolved, 'head').map(({ hunk }) => hunk)).toEqual(diff(head, resolved));
  });
});
