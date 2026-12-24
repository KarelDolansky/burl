import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { editorHunks, editorLines, gitLine, gitLines, gitSelection } from './gitLines';
import type { Hunk } from './hunks';
import { applyReplacement, revertHunk } from './revert';
import { splitLines } from './unified';

let directory: string;

beforeEach(() => {
  directory = mkdtempSync(join(tmpdir(), 'burl-lines-'));
});

afterEach(() => {
  rmSync(directory, { recursive: true });
});

function write(name: string, text: string): string {
  const path = join(directory, name);
  writeFileSync(path, text);
  return path;
}

function git(...parameters: string[]): string {
  return spawnSync('git', parameters, { cwd: directory, encoding: 'utf8' }).stdout;
}

function diff(old: string, current: string): Hunk[] {
  const output = git('diff', '--no-index', '--no-ext-diff', '-U0', write('old', old), write('new', current));
  return [...output.matchAll(/^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@/gm)].map((match) => ({
    oldStart: Number(match[1]),
    oldCount: Number(match[2] ?? 1),
    newStart: Number(match[3]),
    newCount: Number(match[4] ?? 1),
  }));
}

/** The text with every hunk reverted, from the last one, so the lines before it keep their numbers. */
function revertAll(hunks: Hunk[], old: string, current: string): string {
  return hunks.reduceRight(
    (text, hunk) => applyReplacement(text, revertHunk(hunk, old, text, '\n')),
    current,
  );
}

const versions: [name: string, old: string, current: string][] = [
  ['a changed line after a line with a CR', 'one\rtwo\nthree\nfour\n', 'one\rtwo\nthree\nFOUR\n'],
  ['a changed line with a CR', '10%\r20%\ndone\n', '10%\r20%\r30%\ndone\n'],
  ['an added line', '10%\r20%\ndone\n', '10%\r20%\ndone\nadded\n'],
  ['a removed line', '10%\r20%\ngone\n30%\r40%\nlast\n', '10%\r20%\n30%\r40%\nlast\n'],
  ['added first lines', 'last\r', 'first\rsecond\nlast\r'],
  ['CR as the only line end', 'one\rtwo\rthree\r', 'one\rTWO\rthree\r'],
  ['a CR before the end of a line', 'one\r\r\ntwo\r\nthree\r\n', 'one\r\r\ntwo\r\nTHREE\r\n'],
  ['a CR as the last character', 'one\ntwo\n\r', 'ONE\ntwo\n\r'],
];

describe('the lines of git in the editor', () => {
  it.each(versions)('places the hunks of %s', (_, old, current) => {
    const hunks = editorHunks(diff(old, current), old, current);

    const lines = (text: string) => text.replace(/\r\n|\r/g, '\n');
    expect(hunks.length).toBeGreaterThan(0);
    expect(lines(revertAll(hunks, old, current))).toBe(lines(old));
    const oldLines = splitLines(old);
    const newLines = splitLines(current);
    for (const hunk of hunks) {
      expect(hunk.oldStart + hunk.oldCount - 1).toBeLessThanOrEqual(oldLines.length);
      expect(hunk.newStart + hunk.newCount - 1).toBeLessThanOrEqual(newLines.length);
    }
  });

  it.each(versions)('finds the lines that git grep numbers in %s', (_, text) => {
    write('text', text);
    const numbers = gitLines(text);
    const shown = splitLines(text);
    const found = git('grep', '--no-index', '-n', '-a', '-e', '', '--', 'text').split('\n').slice(0, -1);

    expect(found.length).toBeGreaterThan(0);
    for (const [index, line] of found.entries()) {
      const [start, end] = editorLines(numbers, index + 1);
      const content = line.slice(`text:${String(index + 1)}:`.length).replace(/\r$/, '');
      expect(shown.slice(start - 1, end - 1)).toEqual(content.split('\r'));
      for (let shownLine = start; shownLine < end; shownLine++) {
        expect(gitLine(numbers, shownLine)).toBe(index + 1);
      }
    }
  });

  it('leaves the numbers alone when every line ends at LF', () => {
    const hunks = diff('one\r\ntwo\n', 'one\r\nTWO\n');

    expect(gitLines('one\r\ntwo\n')).toBeNull();
    expect(editorHunks(hunks, 'one\r\ntwo\n', 'one\r\nTWO\n')).toBe(hunks);
  });

  it('takes a line of git whole when a part of it is selected', () => {
    const old = 'first\n10%\r20%\ndone\n';
    const current = 'first\n10%\r20%\r30%\nDONE\n';

    expect(gitSelection({ removed: [3], added: [3, 4, 5] }, old, current)).toEqual({
      removed: [2],
      added: [2, 3],
    });
  });
});
