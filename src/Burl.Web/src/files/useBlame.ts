import { useEffect, useState } from 'react';
import { streamBlame, type BlameChunk } from '../api/blame';

/** The blame chunks of a file at a commit as they arrive; a commit's blame never changes, so it is not cached. */
export function useBlame(
  repoId: string,
  commit: string,
  path: string,
): { chunks: BlameChunk[]; done: boolean; error: Error | null } {
  const [state, setState] = useState<{
    key: string;
    chunks: BlameChunk[];
    done: boolean;
    error: Error | null;
  }>({
    key: '',
    chunks: [],
    done: false,
    error: null,
  });
  const key = `${repoId}\n${commit}\n${path}`;

  useEffect(() => {
    const abort = new AbortController();
    const read = async () => {
      let chunks: BlameChunk[] = [];
      try {
        for await (const batch of streamBlame(repoId, commit, path, abort.signal)) {
          chunks = [...chunks, ...batch];
          setState({ key, chunks, done: false, error: null });
        }
        setState({ key, chunks, done: true, error: null });
      } catch (error) {
        if (!abort.signal.aborted) {
          setState({
            key,
            chunks,
            done: true,
            error: error instanceof Error ? error : new Error(String(error)),
          });
        }
      }
    };
    void read();
    return () => {
      abort.abort();
    };
  }, [repoId, commit, path, key]);

  return state.key === key ? state : { chunks: [], done: false, error: null };
}
