import { useQuery } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { useNavigate, useParams, useSearchParams } from 'react-router';
import { fetchComparison } from '../api/branches';
import { fetchRefs } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { LayoutToggle } from '../changes/LayoutToggle';
import { RevisionPicker } from '../changes/RevisionPicker';
import { CommitDetail } from '../history/CommitDetail';
import { CommitFileList } from '../history/CommitFileList';
import { FileDiffPane } from '../history/FileDiffPane';
import { refLabelsByCommit } from '../history/refLabels';
import { ErrorMessage } from '../ui/ErrorMessage';
import { SplitPane } from '../ui/SplitPane';
import { CompareCommits } from './CompareCommits';
import { compareSearch, readCompare, type CompareTab, type CompareTarget } from './compareUrl';
import { visibleText } from '../ui/visibleText';

const button = 'h-6 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover';

/**
 * Compare view (section 5): two revisions (`?a=&b=`), two-dot or three-dot (`?mode=`), the files that differ with
 * their diffs (`?file=`) and the commits of the range with their detail (`?tab=commits&commit=`).
 */
export function CompareView() {
  const { repoId = '' } = useParams();
  const navigate = useNavigate();
  const [search, setSearch] = useSearchParams();
  const target = useMemo(() => readCompare(search), [search]);
  const tab: CompareTab = search.get('tab') === 'commits' ? 'commits' : 'files';
  const openedPath = tab === 'files' ? search.get('file') : null;
  const selectedCommit = tab === 'commits' ? search.get('commit') : null;
  const [picking, setPicking] = useState<'a' | 'b' | null>(null);
  const { a, b, mode } = target;
  const comparison = useQuery({
    queryKey: queryKeys.comparison(repoId, a ?? '', b ?? '', mode),
    queryFn: ({ signal }) => fetchComparison(repoId, a ?? '', b ?? '', mode, signal),
    enabled: a !== null && b !== null,
  });
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const labels = useMemo(() => refLabelsByCommit(refs.data ?? [], null), [refs.data]);

  const compare = (next: CompareTarget) => {
    setSearch((previous) => {
      const params = compareSearch(next);
      const keptTab = previous.get('tab');
      if (keptTab !== null) {
        params.set('tab', keptTab);
      }
      return params;
    });
  };

  const update = (changes: Record<string, string | null>, replace: boolean) => {
    setSearch(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [name, value] of Object.entries(changes)) {
          if (value === null) {
            next.delete(name);
          } else {
            next.set(name, value);
          }
        }
        return next;
      },
      { replace },
    );
  };

  const openFile = (path: string | null) => {
    update({ file: path }, openedPath !== null && path !== null);
  };

  const revisionButton = (side: 'a' | 'b', value: string | null) => (
    <button
      type="button"
      aria-label={side === 'a' ? 'First revision' : 'Second revision'}
      title={side === 'a' ? 'Choose the revision to compare from' : 'Choose the revision to compare'}
      className={`${button} max-w-56 truncate font-mono`}
      onClick={() => {
        setPicking(side);
      }}
    >
      {value === null ? 'Choose…' : visibleText(value)}
    </button>
  );

  const ready = a !== null && b !== null;
  const data = comparison.data;
  const files = (
    <>
      {comparison.error !== null && (
        <div className="p-pad">
          <ErrorMessage error={comparison.error} />
        </div>
      )}
      {comparison.isPending && <p className="p-pad text-muted">Comparing…</p>}
      {data?.files.length === 0 && <p className="p-pad text-muted">No files differ.</p>}
      {data !== undefined && data.files.length > 0 && (
        <CommitFileList
          viewList
          repoId={repoId}
          label="Files of the comparison"
          id={data.b}
          parent={data.from}
          files={data.files}
          openedPath={openedPath}
          onOpenFile={openFile}
        />
      )}
    </>
  );

  const list = (
    <section aria-label="Comparison" className="flex min-h-0 flex-1 flex-col">
      <div
        role="tablist"
        aria-label="Comparison"
        className="flex h-pane-head shrink-0 items-center gap-1 border-b border-border bg-panel-2 px-pad text-small"
      >
        {(['files', 'commits'] as const).map((name) => (
          <button
            key={name}
            type="button"
            role="tab"
            aria-selected={tab === name}
            className={`h-5 rounded-ui px-2 ${tab === name ? 'bg-select font-semibold' : 'text-muted hover:bg-hover'}`}
            onClick={() => {
              update({ tab: name === 'files' ? null : name, file: null, commit: null }, true);
            }}
          >
            {name === 'files'
              ? `Files${data === undefined ? '' : ` ${String(data.files.length)}`}`
              : 'Commits'}
          </button>
        ))}
        <span className="flex-1" />
        {tab === 'files' && <LayoutToggle />}
      </div>
      {tab === 'files' ? (
        files
      ) : (
        <CompareCommits
          repoId={repoId}
          a={a ?? ''}
          b={b ?? ''}
          mode={mode}
          selectedId={selectedCommit}
          onSelect={(id) => {
            update({ commit: id }, true);
          }}
        />
      )}
    </section>
  );

  const content =
    tab === 'files' && openedPath !== null && data !== undefined ? (
      <FileDiffPane
        repoId={repoId}
        id={data.b}
        parent={data.from}
        files={data.files}
        error={null}
        path={openedPath}
        backLabel="Close"
        onOpen={openFile}
        onClose={() => {
          openFile(null);
        }}
      />
    ) : tab === 'commits' && selectedCommit !== null ? (
      <CommitDetail
        key={selectedCommit}
        repoId={repoId}
        commitId={selectedCommit}
        labels={labels.get(selectedCommit) ?? []}
        childIds={[]}
        onSelectCommit={(id) => {
          update({ commit: id }, true);
        }}
        openedPath={null}
        onOpenFile={(path) => {
          void navigate(
            `/repo/${repoId}/history?${new URLSearchParams({ commit: selectedCommit, file: path }).toString()}`,
          );
        }}
      />
    ) : (
      <div className="flex flex-1 items-center justify-center bg-bg text-muted">
        {tab === 'files' ? 'Select a file to see its diff.' : 'Select a commit to see its details.'}
      </div>
    );

  return (
    <section aria-label="Compare view" className="flex min-w-0 flex-1 flex-col bg-bg">
      <div className="flex h-pane-head shrink-0 items-center gap-2 border-b border-border bg-panel-2 px-pad text-small">
        <span className="font-semibold">Compare</span>
        {revisionButton('a', a)}
        <div role="group" aria-label="Comparison mode" className="flex">
          <button
            type="button"
            aria-pressed={mode === 'ThreeDot'}
            title="What the second revision changed since it forked from the first (a...b)"
            className={`h-6 rounded-l-ui border border-border px-2 font-mono ${mode === 'ThreeDot' ? 'bg-select' : 'hover:bg-hover'}`}
            onClick={() => {
              compare({ ...target, mode: 'ThreeDot' });
            }}
          >
            ...
          </button>
          <button
            type="button"
            aria-pressed={mode === 'TwoDot'}
            title="The files of the first revision against those of the second (a..b)"
            className={`h-6 rounded-r-ui border border-l-0 border-border px-2 font-mono ${mode === 'TwoDot' ? 'bg-select' : 'hover:bg-hover'}`}
            onClick={() => {
              compare({ ...target, mode: 'TwoDot' });
            }}
          >
            ..
          </button>
        </div>
        {revisionButton('b', b)}
        <button
          type="button"
          className={button}
          disabled={!ready}
          onClick={() => {
            compare({ a: b, b: a, mode });
          }}
        >
          Swap
        </button>
        <span className="flex-1" />
        {data !== undefined && (
          <span className="truncate text-muted" title={data.mergeBase ?? undefined}>
            {data.mergeBase === null ? 'No common ancestor' : `Merge base ${data.mergeBase.slice(0, 7)}`}
          </span>
        )}
      </div>
      {ready ? (
        <SplitPane storageKey="burl.compare.listWidth" defaultWidth={460} left={list} right={content} />
      ) : (
        <p className="p-pad text-muted">Choose two revisions to compare.</p>
      )}
      {picking !== null && (
        <RevisionPicker
          repoId={repoId}
          path={null}
          title={picking === 'a' ? 'Compare from a branch or revision' : 'Compare with a branch or revision'}
          onChoose={(choice) => {
            setPicking(null);
            compare({ ...target, [picking]: choice.revision });
          }}
          onClose={() => {
            setPicking(null);
          }}
        />
      )}
    </section>
  );
}
