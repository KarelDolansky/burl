import { ApiError } from '../api/problem';

/** The size of files that would be lost, and the limit up to which Burl copies them. */
export interface Oversized {
  totalBytes: number;
  maxBytes: number;
}

/** The sizes when a write was refused because its files are too large to copy; null for any other error. */
export function oversizedOf(error: unknown): Oversized | null {
  return error instanceof ApiError && error.kind === 'discard-too-large'
    ? { totalBytes: error.problem?.totalBytes ?? 0, maxBytes: error.problem?.maxBytes ?? 0 }
    : null;
}
