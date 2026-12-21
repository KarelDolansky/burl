import { useQuery } from '@tanstack/react-query';
import { useContext, useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { useMatch, useNavigate, useSearchParams } from 'react-router';
import { fetchTrackedFiles } from '../api/files';
import { queryKeys } from '../api/queryKeys';
import { readFilesLocation, writeFilesLocation } from '../files/filesUrl';
import { useCommand } from '../keyboard/useCommand';
import { ErrorMessage } from '../ui/ErrorMessage';
import { quickOpenLimit, type PathMatch, type PathSearchResult } from './pathIndex';
import { PathSearchContext, type PathSearch } from './pathSearch';

/**
 * Quick-open of a repository tab (`Ctrl+P`, plan 4.10): fuzzy search over the tracked paths, which are listed once
 * and listed again after the index changes. The search runs in a worker created on first use. A bare repository has
 * no index, so the command is off there.
 */
export function QuickOpen({ repoId, available }: { repoId: string; available: boolean }) {
  const createSearch = useContext(PathSearchContext);
  const [search, setSearch] = useState<PathSearch | null>(null);
  const [open, setOpen] = useState(false);

  useCommand(
    'file.quickOpen',
    () => {
      if (search === null) {
        setSearch(createSearch());
      }
      setOpen(true);
    },
    available,
  );

  useEffect(
    () =>
      search === null
        ? undefined
        : () => {
            search.dispose();
          },
    [search],
  );

  return open && search !== null ? (
    <QuickOpenDialog
      repoId={repoId}
      search={search}
      onClose={() => {
        setOpen(false);
      }}
    />
  ) : null;
}

/** The characters of `text` from `offset`, with those at `positions` marked. */
function Highlighted({
  text,
  offset,
  positions,
}: {
  text: string;
  offset: number;
  positions: ReadonlySet<number>;
}) {
  const parts: { text: string; matched: boolean }[] = [];
  for (let index = 0; index < text.length; index++) {
    const matched = positions.has(offset + index);
    const last = parts.at(-1);
    if (last?.matched === matched) {
      last.text += text.charAt(index);
    } else {
      parts.push({ text: text.charAt(index), matched });
    }
  }
  return (
    <>
      {parts.map((part, index) =>
        part.matched ? (
          <mark key={index} className="bg-transparent font-semibold text-accent">
            {part.text}
          </mark>
        ) : (
          part.text
        ),
      )}
    </>
  );
}

function MatchContent({ match }: { match: PathMatch }) {
  const nameStart = match.path.lastIndexOf('/') + 1;
  const positions = new Set(match.positions);
  return (
    <>
      <span className="shrink-0">
        <Highlighted text={match.path.slice(nameStart)} offset={nameStart} positions={positions} />
      </span>
      {nameStart > 0 && (
        <span className="truncate text-small text-muted">
          <Highlighted text={match.path.slice(0, nameStart - 1)} offset={0} positions={positions} />
        </span>
      )}
    </>
  );
}

function QuickOpenDialog({
  repoId,
  search,
  onClose,
}: {
  repoId: string;
  search: PathSearch;
  onClose: () => void;
}) {
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const navigate = useNavigate();
  const onFilesView = useMatch('/repo/:repoId/files') !== null;
  const [searchParams] = useSearchParams();
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  const [result, setResult] = useState<PathSearchResult | null>(null);
  const files = useQuery({
    queryKey: queryKeys.trackedFiles(repoId),
    queryFn: ({ signal }) => fetchTrackedFiles(repoId, signal),
    staleTime: Infinity,
  });
  const paths = files.data;
  const matches = result?.matches ?? [];
  const current = Math.min(active, matches.length - 1);

  useEffect(() => {
    input.current?.focus();
  }, []);

  useEffect(() => {
    if (paths !== undefined) {
      search.setPaths(paths);
    }
  }, [search, paths]);

  useEffect(() => {
    if (paths === undefined) {
      return undefined;
    }
    let latest = true;
    void search.search(query, quickOpenLimit).then((found) => {
      if (latest) {
        setResult(found);
      }
    });
    return () => {
      latest = false;
    };
  }, [search, paths, query]);

  useEffect(() => {
    document.getElementById(`${id}-option-${String(current)}`)?.scrollIntoView({ block: 'nearest' });
  }, [id, current]);

  const choose = (match: PathMatch | undefined) => {
    if (match === undefined) {
      return;
    }
    const rev = onFilesView ? readFilesLocation(searchParams).rev : null;
    const target = writeFilesLocation(new URLSearchParams(), {
      rev,
      path: match.path,
      tab: 'preview',
      line: null,
      end: null,
      commit: null,
    });
    onClose();
    void navigate(`/repo/${repoId}/files?${target.toString()}`);
  };

  const onKeyDown = (event: KeyboardEvent) => {
    const targets: Record<string, number> = {
      ArrowDown: current + 1,
      ArrowUp: current - 1,
      PageDown: current + 10,
      PageUp: current - 10,
    };
    const target = targets[event.key];
    if (target !== undefined) {
      event.preventDefault();
      setActive(Math.max(0, Math.min(target, matches.length - 1)));
    } else if (event.key === 'Enter') {
      event.preventDefault();
      choose(matches[current]);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      onClose();
    }
  };

  const shown = result !== null && result.query === query;
  const hidden = result === null ? 0 : result.total - matches.length;
  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center bg-black/30 pt-[12vh]"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget) {
          onClose();
        }
      }}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label="Go to file"
        className="flex max-h-[70vh] w-[640px] max-w-[calc(100vw-2rem)] flex-col overflow-hidden rounded-ui border border-border bg-panel shadow-lg"
        onKeyDown={onKeyDown}
      >
        <div className="border-b border-border p-pad">
          <input
            ref={input}
            role="combobox"
            aria-expanded="true"
            aria-controls={`${id}-list`}
            aria-activedescendant={matches.length === 0 ? undefined : `${id}-option-${String(current)}`}
            aria-label="File name or path"
            placeholder="File name or path"
            className="w-full rounded-ui border border-border bg-bg px-2 py-1 outline-none focus-visible:border-focus"
            value={query}
            onChange={(event) => {
              setQuery(event.target.value);
              setActive(0);
            }}
          />
        </div>
        {files.error !== null && (
          <div className="border-b border-border p-pad">
            <ErrorMessage error={files.error} />
          </div>
        )}
        <div
          id={`${id}-list`}
          role="listbox"
          aria-label="Files"
          aria-busy={!shown}
          className="min-h-0 flex-1 overflow-y-auto py-1"
        >
          {files.isPending && <p className="px-pad py-1 text-muted">Listing files…</p>}
          {shown && matches.length === 0 && <p className="px-pad py-1 text-muted">No file matches.</p>}
          {matches.map((match, index) => (
            <div
              key={match.path}
              id={`${id}-option-${String(index)}`}
              role="option"
              aria-selected={index === current}
              title={match.path}
              className={`flex h-row cursor-default items-baseline gap-2 px-pad ${
                index === current ? 'bg-select' : 'hover:bg-hover'
              }`}
              onMouseMove={() => {
                setActive(index);
              }}
              onClick={() => {
                choose(match);
              }}
            >
              <MatchContent match={match} />
            </div>
          ))}
          {hidden > 0 && (
            <p className="px-pad text-small text-muted">{hidden} more. Type to narrow the list.</p>
          )}
        </div>
      </div>
    </div>
  );
}
