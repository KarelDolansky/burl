import { keepPreviousData, useMutation, useQuery } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { reportReady } from '../api/appInfo';
import { closeDifftool, fetchDifftoolFiles } from '../api/difftool';
import { queryKeys } from '../api/queryKeys';
import { useApplyAppearance } from '../app/useApplyAppearance';
import { usePreferences } from '../app/usePreferences';
import { DiffView } from '../diff/DiffView';
import { KeyboardProvider } from '../keyboard/KeyboardProvider';
import { useCommand, useKeymap } from '../keyboard/useCommand';
import { useShortcutOverrides } from '../keyboard/useShortcutOverrides';
import { ErrorMessage } from '../ui/ErrorMessage';

function Difftool({ close }: { close: () => void }) {
  const { preferences } = usePreferences();
  const keymap = useKeymap();
  const [full, setFull] = useState(false);
  const [encoding, setEncoding] = useState<string | null>(null);
  const whitespace = preferences?.whitespace ?? 'None';
  const files = useQuery({
    queryKey: queryKeys.difftool(whitespace, full, encoding),
    queryFn: () => fetchDifftoolFiles(whitespace, full, encoding),
    enabled: preferences !== undefined,
    placeholderData: keepPreviousData,
  });
  useCommand('tab.close', close);
  useCommand('view.refresh', () => {
    void files.refetch();
  });

  return (
    <div className="flex h-full flex-col">
      <header className="flex h-pane-head shrink-0 items-center gap-2 border-b border-border bg-panel-2 px-pad text-small">
        <h1 className="min-w-0 truncate font-semibold">Compare two files</h1>
        <span className="flex-1" />
        <button
          type="button"
          className="h-6 rounded-ui border border-border bg-panel px-3 hover:bg-hover"
          title={keymap.describe('Close and go on with the next file', 'tab.close')}
          onClick={close}
        >
          Done
        </button>
      </header>
      {files.error !== null ? (
        <div className="p-pad">
          <ErrorMessage error={files.error} />
        </div>
      ) : files.data === undefined ? (
        <div className="flex flex-1 items-center justify-center bg-bg text-muted">Loading…</div>
      ) : (
        <DiffView
          fileKey="difftool"
          title={files.data.title}
          old={{ path: files.data.title, label: files.data.oldLabel, content: files.data.old }}
          current={{ path: files.data.title, label: files.data.newLabel, content: files.data.current }}
          hunks={files.data.hunks}
          isBinary={false}
          mode={null}
          lineEndings={files.data.lineEndings}
          entry={null}
          onNavigateFile={() => false}
          onLoadFull={() => {
            setFull(true);
          }}
          pickedEncoding={encoding}
          onPickEncoding={setEncoding}
        />
      )}
    </div>
  );
}

/** The window of `burl difftool`: two files and nothing of a repository. Closing it ends the process git waits for. */
export function DifftoolPage() {
  const { preferences } = usePreferences();
  const { overrides, loaded } = useShortcutOverrides();
  const close = useMutation({ mutationFn: closeDifftool });
  useApplyAppearance(preferences);

  useEffect(() => {
    if (loaded) {
      void reportReady();
    }
  }, [loaded]);

  if (close.isSuccess) {
    return (
      <main className="flex h-full items-center justify-center bg-bg text-muted">
        You can close this tab.
      </main>
    );
  }

  return (
    <KeyboardProvider overrides={overrides}>
      {close.error !== null && <ErrorMessage error={close.error} />}
      <Difftool
        close={() => {
          close.mutate();
        }}
      />
    </KeyboardProvider>
  );
}
