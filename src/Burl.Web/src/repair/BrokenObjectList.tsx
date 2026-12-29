import type { BrokenObject } from '../api/repair';
import { visibleText } from '../ui/visibleText';

/** A list of more is no use to a reader, and slow. */
const maxShown = 200;

const kinds: Record<BrokenObject['kind'], string> = {
  Commit: 'Commit',
  Directory: 'Folder',
  File: 'File',
  Unknown: 'Object',
};

const sources: Record<BrokenObject['source'], string | null> = {
  None: null,
  WorkingTree: 'from your folder',
  Index: 'from the index',
  Reflog: 'from the reflog',
  DamagedFile: 'from the damaged file',
  Repository: 'another copy in the repository',
};

/** What brings an object back, or where it is missing or damaged. */
function originOf({ source, borrowedFrom, isInDamagedPack, isMissing }: BrokenObject): string | null {
  return (
    sources[source] ??
    (borrowedFrom !== null ? 'borrowed' : isInDamagedPack ? 'in a pack' : isMissing ? 'missing' : null)
  );
}

function nameOf({ id, kind, path, subject }: BrokenObject): string {
  const short = id.slice(0, 7);
  if (kind === 'Commit') {
    return subject === null || subject === '' ? short : `${short} ${subject}`;
  }
  return path === null ? short : kind === 'Directory' && path === '' ? 'the top folder' : path;
}

/** Names damaged or missing objects, with what each is made from when it can be. */
export function BrokenObjectList({ title, objects }: { title: string; objects: readonly BrokenObject[] }) {
  if (objects.length === 0) {
    return null;
  }

  return (
    <section className="flex flex-col gap-1">
      <h3 className="font-semibold">
        {title} ({objects.length})
      </h3>
      <ul
        aria-label={title}
        className="max-h-[22vh] overflow-y-auto rounded-ui border border-border bg-bg px-2 py-1 text-small"
      >
        {objects.slice(0, maxShown).map((object) => (
          <li key={object.id} title={object.id} className="flex items-baseline gap-2">
            <span className="w-14 shrink-0 text-muted">{kinds[object.kind]}</span>
            <span className="min-w-0 flex-1 truncate">{visibleText(nameOf(object))}</span>
            <span className="shrink-0 text-muted">{originOf(object)}</span>
          </li>
        ))}
        {objects.length > maxShown && <li className="text-muted">and {objects.length - maxShown} more</li>}
      </ul>
    </section>
  );
}
