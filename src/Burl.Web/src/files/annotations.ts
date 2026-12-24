import type { BlameChunk, BlameCommit } from '../api/blame';
import { editorLines, type GitLines } from '../diff/gitLines';

/** Who last changed one line of the annotated file. */
export interface LineAnnotation {
  commitId: string;
  /** The line's number in the commit's version of the file. */
  sourceLine: number;
  /** The file's path in that commit. */
  sourcePath: string;
  /** The first of consecutive lines from the same commit; the gutter labels only these. */
  groupStart: boolean;
}

/** The blame of a file as far as it has arrived. */
export interface Annotations {
  /** Index 0 is line 1; lines whose chunk has not arrived are undefined. */
  lines: (LineAnnotation | undefined)[];
  commits: ReadonlyMap<string, BlameCommit>;
}

/**
 * The annotation of every line covered by the chunks so far, with the groups of consecutive lines. `numbers` says which
 * lines of the editor show each of git's lines.
 */
export function annotate(
  chunks: readonly BlameChunk[],
  lineCount: number,
  numbers: GitLines = null,
): Annotations {
  const lines: (LineAnnotation | undefined)[] = Array.from({ length: lineCount });
  const commits = new Map<string, BlameCommit>();
  for (const chunk of chunks) {
    if (chunk.commit !== null) {
      commits.set(chunk.commitId, chunk.commit);
    }
    for (let offset = 0; offset < chunk.lineCount; offset++) {
      const [start, end] = editorLines(numbers, chunk.startLine + offset);
      for (let index = start - 1; index < Math.min(end - 1, lineCount); index++) {
        lines[index] = {
          commitId: chunk.commitId,
          sourceLine: chunk.sourceStartLine + offset,
          sourcePath: chunk.sourcePath,
          groupStart: false,
        };
      }
    }
  }
  lines.forEach((line, index) => {
    if (line !== undefined) {
      line.groupStart = lines[index - 1]?.commitId !== line.commitId;
    }
  });
  return { lines, commits };
}

/**
 * The age of each commit from 0 (newest) to 1 (oldest), by rank of author date, so the colours spread evenly however
 * the dates cluster.
 */
export function ageOf(commits: ReadonlyMap<string, BlameCommit>): Map<string, number> {
  const byDate = [...commits.values()].sort(
    (a, b) => Date.parse(b.authorDate) - Date.parse(a.authorDate) || a.id.localeCompare(b.id),
  );
  const last = Math.max(1, byDate.length - 1);
  return new Map(byDate.map((commit, rank) => [commit.id, rank / last]));
}

/** Where "Annotate previous revision" goes from a line: the parent the line's commit changed it from. */
export interface AnnotateStep {
  rev: string;
  path: string;
  line: number;
}

/** The previous revision of a line, or null when its commit added it (nothing older to annotate). */
export function previousStep(
  annotation: LineAnnotation,
  commit: BlameCommit | undefined,
): AnnotateStep | null {
  if (commit?.previousCommit == null || commit.previousPath == null) {
    return null;
  }
  return { rev: commit.previousCommit, path: commit.previousPath, line: annotation.sourceLine };
}
