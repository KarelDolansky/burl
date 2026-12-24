import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect } from 'react';
import { dismissDamagedFiles, fetchDamagedFiles, subscribeAppEvent } from '../api/appInfo';
import { queryKeys } from '../api/queryKeys';

const listedValues = 3;

function consequence(leftOut: string[]): string {
  if (leftOut.length === 0) {
    return 'its defaults are used';
  }

  const all = [...new Set(leftOut.map(nameOf))];
  const names = all.filter((name) => !all.some((whole) => name.startsWith(`${whole}.`)));
  const more = names.length - listedValues;
  return `left out ${names.slice(0, listedValues).join(', ')}${more > 0 ? ` and ${String(more)} more` : ''}`;
}

function nameOf(path: string): string {
  const name = path.replace(/^\$\.?/, '');
  const list = /^(.*?)\[\d+\]/.exec(name)?.[1];
  return list === undefined ? name : `a part of ${list}`;
}

/** Tells that a file with the user's settings, trusted repositories or tabs was damaged and where it was kept. */
export function DamagedFilesNotice() {
  const queryClient = useQueryClient();
  const files = useQuery({ queryKey: queryKeys.damagedFiles, queryFn: fetchDamagedFiles });

  useEffect(
    () =>
      subscribeAppEvent('damaged-files-changed', () => {
        void queryClient.invalidateQueries({ queryKey: queryKeys.damagedFiles });
      }),
    [queryClient],
  );

  if (files.data === undefined || files.data.length === 0) {
    return null;
  }

  return (
    <div
      role="status"
      aria-label="Damaged files"
      className="flex items-start gap-2 border-b border-border bg-mod-bg px-pad py-1 text-small"
    >
      <div className="flex min-w-0 flex-1 flex-col gap-0.5">
        <p>
          {files.data.length === 1
            ? 'A file of Burl was damaged:'
            : `${String(files.data.length)} files of Burl were damaged:`}
        </p>
        <ul className="flex flex-col">
          {files.data.map((file) => (
            <li key={file.path} className="truncate" title={file.reason}>
              <span className="font-mono">{file.path}</span>: {consequence(file.leftOut)}{' '}
              {file.keptAs != null && (
                <span className="text-muted">
                  (kept as <span className="font-mono">{file.keptAs}</span>)
                </span>
              )}
            </li>
          ))}
        </ul>
      </div>
      <button
        type="button"
        className="h-6 rounded-ui border border-border bg-panel-2 px-2 hover:bg-hover"
        onClick={() => {
          queryClient.setQueryData(queryKeys.damagedFiles, []);
          void dismissDamagedFiles();
        }}
      >
        Dismiss
      </button>
    </div>
  );
}
