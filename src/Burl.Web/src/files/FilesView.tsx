import { useQueries } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { useParams, useSearchParams } from 'react-router';
import { fetchTree, type TreeEntry, type TreeListing } from '../api/files';
import { queryKeys } from '../api/queryKeys';
import { RevisionPicker, type ChosenRevision } from '../changes/RevisionPicker';
import { ErrorMessage } from '../ui/ErrorMessage';
import { PaneHeader } from '../ui/PaneHeader';
import { SplitPane } from '../ui/SplitPane';
import { FileHistory } from './FileHistory';
import { FilePreview } from './FilePreview';
import { FileTree } from './FileTree';
import {
  parentDirectories,
  readFilesLocation,
  writeFilesLocation,
  type FileTab,
  type FilesLocation,
} from './filesUrl';
import { treeRows } from './treeRows';

const tabs: { id: FileTab; label: string }[] = [
  { id: 'preview', label: 'Preview' },
  { id: 'history', label: 'History' },
];

/** The revision to keep in the URL for a choice: a name follows its ref, a picked commit stays that commit. */
function revisionOf(choice: ChosenRevision): string {
  return choice.label === choice.commit.slice(0, choice.label.length) ? choice.commit : choice.label;
}

/** A full commit id shortened to seven characters; names and expressions as they are. */
function shortRevision(rev: string): string {
  return /^[0-9a-f]{40}([0-9a-f]{24})?$/.test(rev) ? rev.slice(0, 7) : rev;
}

/**
 * Files view (section 5): the repository tree at HEAD or any revision, loaded one directory at a time, and the
 * selected file's preview or history. The revision, file, tab and selected history commit live in the URL.
 */
export function FilesView() {
  const { repoId = '' } = useParams();
  const [search, setSearch] = useSearchParams();
  const location = useMemo(() => readFilesLocation(search), [search]);
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(
    () => new Set(location.path === null ? [] : parentDirectories(location.path)),
  );
  const [cursor, setCursor] = useState<string | null>(location.path);
  const [picking, setPicking] = useState(false);

  const [shownPath, setShownPath] = useState(location.path);
  if (location.path !== shownPath) {
    setShownPath(location.path);
    if (location.path !== null) {
      const parents = parentDirectories(location.path);
      setExpanded((previous) =>
        parents.every((dir) => previous.has(dir)) ? previous : new Set([...previous, ...parents]),
      );
      setCursor(location.path);
    }
  }

  const dirs = useMemo(() => ['', ...expanded], [expanded]);
  const listings = useQueries({
    queries: dirs.map((dir) => ({
      queryKey: queryKeys.tree(repoId, location.rev, dir),
      queryFn: () => fetchTree(repoId, location.rev, dir),
    })),
    combine: (results) => results,
  });
  const loaded = useMemo(() => {
    const map = new Map<string, TreeListing>();
    listings.forEach((result, index) => {
      const dir = dirs[index];
      if (dir !== undefined && result.data !== undefined) {
        map.set(dir, result.data);
      }
    });
    return map;
  }, [listings, dirs]);
  const rows = useMemo(() => treeRows(loaded, expanded), [loaded, expanded]);
  const top = listings[0];
  const commit = top?.data?.commit ?? null;

  const navigate = (change: Partial<FilesLocation>) => {
    setSearch((previous) => writeFilesLocation(previous, { ...readFilesLocation(previous), ...change }), {
      replace: true,
    });
  };

  const select = (entry: TreeEntry) => {
    setCursor(entry.path);
    if (entry.kind !== 'Directory' && entry.path !== location.path) {
      navigate({ path: entry.path, commit: null });
    }
  };

  const toggle = (path: string) => {
    setExpanded((previous) => {
      const next = new Set(previous);
      if (!next.delete(path)) {
        next.add(path);
      }
      return next;
    });
  };

  const tree = (
    <>
      <PaneHeader title="Files" detail={commit === null ? undefined : commit.slice(0, 7)}>
        <button
          type="button"
          title="Show the files at a branch or revision"
          className="h-5 max-w-40 truncate rounded-ui border border-border bg-bg px-2 hover:bg-hover"
          onClick={() => {
            setPicking(true);
          }}
        >
          {location.rev === null ? 'HEAD' : shortRevision(location.rev)}
        </button>
        {location.rev !== null && (
          <button
            type="button"
            className="h-5 rounded-ui border border-border bg-bg px-2 hover:bg-hover"
            onClick={() => {
              navigate({ rev: null, commit: null });
            }}
          >
            HEAD
          </button>
        )}
      </PaneHeader>
      {top?.error != null && (
        <div className="p-pad">
          <ErrorMessage error={top.error} />
        </div>
      )}
      {top?.data !== undefined && commit === null && <p className="p-pad text-muted">No commits yet.</p>}
      <FileTree rows={rows} selectedPath={cursor} onSelect={select} onToggle={toggle} />
    </>
  );

  const panel =
    location.path === null || commit === null ? (
      <p className="p-pad text-muted">Select a file to see its content and history.</p>
    ) : (
      <>
        <PaneHeader title={location.path.split('/').pop() ?? location.path} detail={location.path}>
          <div role="tablist" aria-label="File panel" className="flex gap-1">
            {tabs.map((tab) => (
              <button
                key={tab.id}
                type="button"
                role="tab"
                aria-selected={location.tab === tab.id}
                className={`h-5 rounded-ui border px-2 ${
                  location.tab === tab.id ? 'border-focus bg-select' : 'border-border bg-bg hover:bg-hover'
                }`}
                onClick={() => {
                  navigate({ tab: tab.id });
                }}
              >
                {tab.label}
              </button>
            ))}
          </div>
        </PaneHeader>
        {location.tab === 'preview' ? (
          <FilePreview
            key={`${commit}:${location.path}`}
            repoId={repoId}
            commit={commit}
            path={location.path}
          />
        ) : (
          <FileHistory
            repoId={repoId}
            commit={commit}
            path={location.path}
            selectedId={location.commit}
            onSelect={(id) => {
              navigate({ commit: id });
            }}
          />
        )}
      </>
    );

  return (
    <>
      <SplitPane storageKey="burl.files.treeWidth" defaultWidth={300} left={tree} right={panel} />
      {picking && (
        <RevisionPicker
          repoId={repoId}
          path={null}
          onChoose={(choice) => {
            setPicking(false);
            navigate({ rev: revisionOf(choice), commit: null });
          }}
          onClose={() => {
            setPicking(false);
          }}
        />
      )}
    </>
  );
}
