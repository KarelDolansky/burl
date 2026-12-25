import type { Oversized } from './oversized';

function megabytes(bytes: number): string {
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/** Says in a dialog that a write would be final, because its files are too large to copy. */
export function TooLargeToCopy({ size }: { size: Oversized }) {
  return (
    <p>
      The files are too large to keep a copy ({megabytes(size.totalBytes)}, the limit is{' '}
      {megabytes(size.maxBytes)}). This cannot be undone.
    </p>
  );
}
