import { useQuery } from '@tanstack/react-query';
import { lazy, Suspense, useState } from 'react';
import { queryKeys } from '../api/queryKeys';
import { fetchFile } from '../api/repositories';
import { describeContent } from '../diff/contentDescription';
import { ErrorMessage } from '../ui/ErrorMessage';
import type { LineRange } from './selectionLines';
import { editorViews } from '../app/editorViews';

const TextPreview = lazy(() => editorViews.textPreview().then((module) => ({ default: module.TextPreview })));

/** The content of a file at a commit: text in a read-only editor, an image, or why there is nothing to show. */
export function FilePreview({
  repoId,
  commit,
  path,
  onSelectLines,
  onShowSelectionHistory,
}: {
  repoId: string;
  commit: string;
  path: string;
  onSelectLines: (range: LineRange) => void;
  onShowSelectionHistory: () => void;
}) {
  const [full, setFull] = useState(false);
  const content = useQuery({
    queryKey: queryKeys.file(repoId, commit, path, full, null),
    queryFn: ({ signal }) => fetchFile(repoId, commit, path, full ? { full: true } : {}, signal),
    staleTime: Number.POSITIVE_INFINITY,
  });

  if (content.error !== null) {
    return (
      <div className="p-pad">
        <ErrorMessage error={content.error} />
      </div>
    );
  }
  const data = content.data;
  if (data === undefined) {
    return <p className="p-pad text-muted">Loading…</p>;
  }
  if (data.kind === 'Text') {
    return (
      <Suspense
        fallback={<div className="flex flex-1 items-center justify-center bg-bg text-muted">Loading…</div>}
      >
        <TextPreview
          path={path}
          text={data.text ?? ''}
          onSelectLines={onSelectLines}
          onShowSelectionHistory={onShowSelectionHistory}
        />
      </Suspense>
    );
  }
  return (
    <div className="flex min-h-0 flex-1 flex-col items-center justify-center gap-3 overflow-auto bg-bg p-6 text-center">
      <p className="text-muted">{describeContent(data)}</p>
      {data.kind === 'Image' && data.imageBase64 !== undefined && data.imageBase64 !== null && (
        <img
          src={`data:${data.mediaType ?? 'image/png'};base64,${data.imageBase64}`}
          alt={path}
          className="max-h-full max-w-full border border-border object-contain"
        />
      )}
      {data.kind === 'TooLarge' && (
        <button
          type="button"
          className="h-7 rounded-ui border border-border bg-panel-2 px-3 hover:bg-hover"
          onClick={() => {
            setFull(true);
          }}
        >
          Load anyway
        </button>
      )}
    </div>
  );
}
