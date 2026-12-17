import { describe, expect, it } from 'vitest';
import type { BlameChunk, BlameCommit } from '../api/blame';
import { ageOf, annotate, previousStep } from './annotations';

function commit(id: string, date: string, previous: [string, string] | null = null): BlameCommit {
  return {
    id,
    authorName: 'Alice Example',
    authorEmail: 'alice@example.com',
    authorDate: date,
    committerName: 'Alice Example',
    committerEmail: 'alice@example.com',
    committerDate: date,
    summary: `Commit ${id}`,
    isBoundary: previous === null,
    previousCommit: previous?.[0] ?? null,
    previousPath: previous?.[1] ?? null,
  };
}

const old = commit('a'.repeat(40), '2025-01-01T00:00:00Z');
const recent = commit('b'.repeat(40), '2026-01-01T00:00:00Z', ['c'.repeat(40), 'src/old.ts']);

function chunk(of: BlameCommit, startLine: number, lineCount: number, first: boolean): BlameChunk {
  return {
    commitId: of.id,
    startLine,
    lineCount,
    sourceStartLine: startLine + 10,
    sourcePath: 'src/old.ts',
    commit: first ? of : null,
  };
}

describe('annotate', () => {
  it('annotates the lines of the chunks so far and groups consecutive lines of a commit', () => {
    const { lines, commits } = annotate(
      [chunk(recent, 3, 2, true), chunk(old, 1, 2, true), chunk(recent, 5, 1, false)],
      7,
    );

    expect(lines.map((line) => line?.commitId[0])).toEqual(['a', 'a', 'b', 'b', 'b', undefined, undefined]);
    expect(lines.map((line) => line?.groupStart)).toEqual([
      true,
      false,
      true,
      false,
      false,
      undefined,
      undefined,
    ]);
    expect(lines[3]?.sourceLine).toBe(14);
    expect([...commits.keys()]).toEqual([recent.id, old.id]);
  });

  it('ranks commits from newest to oldest', () => {
    const middle = commit('d'.repeat(40), '2025-06-01T00:00:00Z');
    const ages = ageOf(new Map([old, recent, middle].map((c) => [c.id, c])));

    expect([ages.get(recent.id), ages.get(middle.id), ages.get(old.id)]).toEqual([0, 0.5, 1]);
  });

  it('steps to the parent and path the line was changed from', () => {
    const { lines } = annotate([chunk(recent, 1, 1, true)], 1);
    const line = lines[0];

    expect(line).toBeDefined();
    if (line !== undefined) {
      expect(previousStep(line, recent)).toEqual({ rev: 'c'.repeat(40), path: 'src/old.ts', line: 11 });
      expect(previousStep(line, old)).toBeNull();
    }
  });
});
