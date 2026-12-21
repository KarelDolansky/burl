// Plan 4.10: the quick-open result update per keystroke over 200k paths (< 50 ms). It runs the matcher of the Web
// Worker directly, so it measures the search itself; posting the query and the result adds well under a millisecond.
// The paths are the tracked paths of the given repository, repeated under numbered top-level directories until
// there are 200k. Writes the result file that `Burl.Benchmarks compare` reads; exit code 1 when the target is missed.
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { parseArgs } from 'node:util';
import { PathIndex, quickOpenLimit } from '../src/quickOpen/pathIndex.ts';

const pathCount = 200_000;
const iterations = 5;
const queryCount = 8;
const targetMilliseconds = 50;

interface Measurement {
  name: string;
  milliseconds: number;
  targetMilliseconds?: number;
}

function median(values: number[]): number {
  const sorted = [...values].sort((a, b) => a - b);
  const middle = Math.floor(sorted.length / 2);
  return sorted.length % 2 === 1
    ? (sorted[middle] ?? 0)
    : ((sorted[middle - 1] ?? 0) + (sorted[middle] ?? 0)) / 2;
}

function trackedPaths(repository: string): string[] {
  const output = execFileSync('git', ['-C', repository, 'ls-files', '-z'], {
    encoding: 'utf8',
    maxBuffer: 1 << 30,
  });
  const paths = output.split('\0').filter((path) => path !== '');
  if (paths.length === 0) {
    throw new Error(`${repository} has no tracked files.`);
  }
  return paths;
}

function repeatTo(paths: string[], count: number): string[] {
  const repeated = [...paths];
  for (let copy = 1; repeated.length < count; copy++) {
    for (const path of paths) {
      if (repeated.length === count) {
        break;
      }
      repeated.push(`copy${String(copy)}/${path}`);
    }
  }
  return repeated;
}

/** What a user types to find a file: its name without the extension, and its parent directory with the name. */
function queriesFor(paths: string[]): string[] {
  const queries: string[] = [];
  for (let n = 0; n < queryCount; n++) {
    const path = paths[Math.floor(((n + 0.5) * paths.length) / queryCount)] ?? '';
    const segments = path.split('/');
    const name = (segments.at(-1) ?? '').replace(/\.[^.]*$/, '');
    queries.push(n % 2 === 0 ? name : `${segments.at(-2) ?? ''}/${name}`);
  }
  return queries;
}

function measure(paths: string[]): Measurement[] {
  const index = new PathIndex();
  const indexTimes: number[] = [];
  const keystrokes = new Map<string, number[]>();
  const queries = queriesFor(paths);
  for (let iteration = 0; iteration < iterations; iteration++) {
    const started = performance.now();
    index.replace(paths);
    indexTimes.push(performance.now() - started);
    for (const query of queries) {
      index.search('', quickOpenLimit);
      for (let length = 1; length <= query.length; length++) {
        const typed = query.slice(0, length);
        const before = performance.now();
        index.search(typed, quickOpenLimit);
        const elapsed = performance.now() - before;
        const key = `${query}\0${String(length)}`;
        keystrokes.set(key, [...(keystrokes.get(key) ?? []), elapsed]);
      }
    }
  }
  const slowestKeystroke = Math.max(...[...keystrokes.values()].map(median));
  return [
    { name: 'quick-open-index', milliseconds: median(indexTimes) },
    { name: 'quick-open-keystroke', milliseconds: slowestKeystroke, targetMilliseconds },
  ];
}

const { values } = parseArgs({
  options: { repository: { type: 'string' }, output: { type: 'string' } },
});
if (values.repository === undefined || values.output === undefined) {
  throw new Error('Usage: node bench-quick-open.ts --repository <path> --output <file>');
}

const paths = repeatTo(trackedPaths(resolve(values.repository)), pathCount);
const measurements = measure(paths);
for (const m of measurements) {
  const target = m.targetMilliseconds === undefined ? '' : `   target < ${String(m.targetMilliseconds)} ms`;
  console.log(`${m.name.padEnd(24)} ${m.milliseconds.toFixed(1).padStart(10)} ms${target}`);
}
const output = resolve(values.output);
mkdirSync(dirname(output), { recursive: true });
writeFileSync(output, JSON.stringify({ measurements }, null, 2));
if (measurements.some((m) => m.targetMilliseconds !== undefined && m.milliseconds > m.targetMilliseconds)) {
  process.exitCode = 1;
}
