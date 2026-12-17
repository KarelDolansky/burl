import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useMemo, useRef, useState, type DragEvent, type SyntheticEvent } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { fetchAppInfo, pickFolder } from '../api/appInfo';
import { fetchPreviousTabs, restorePreviousTabs } from '../api/appState';
import { queryKeys } from '../api/queryKeys';
import { fetchSettings, removeRecentRepository } from '../api/settings';
import { droppedPaths } from '../app/paths';
import { useOpenRepository } from '../app/useOpenRepository';
import { useApplyRestoredTabs } from '../tabs/useApplyRestoredTabs';
import { ErrorMessage } from '../ui/ErrorMessage';
import { CloseIcon, FolderIcon } from '../ui/icons';
import { startRequestOf } from './startRequest';

const buttonClass =
  'flex h-7 items-center gap-2 rounded-ui border border-border bg-panel-2 px-3 hover:bg-hover disabled:opacity-50';

function RecentRepositories({ onOpen, disabled }: { onOpen: (path: string) => void; disabled: boolean }) {
  const queryClient = useQueryClient();
  const settings = useQuery({ queryKey: queryKeys.settings, queryFn: fetchSettings });
  const remove = useMutation({
    mutationFn: removeRecentRepository,
    onSuccess: (updated) => {
      queryClient.setQueryData(queryKeys.settings, updated);
    },
  });
  const recent = settings.data?.recentRepositories ?? [];

  if (recent.length === 0) {
    return null;
  }

  return (
    <section aria-labelledby="recent-heading" className="flex flex-col gap-1">
      <h2 id="recent-heading" className="text-small font-semibold tracking-[0.04em] text-muted uppercase">
        Recent
      </h2>
      <ul className="flex flex-col">
        {recent.map((repository) => (
          <li key={repository.path} className="group flex h-row items-center rounded-ui hover:bg-hover">
            <button
              type="button"
              disabled={disabled || !repository.exists}
              title={repository.exists ? repository.path : `${repository.path} (missing)`}
              className="flex min-w-0 flex-1 items-baseline gap-2 px-pad text-left disabled:opacity-50"
              onClick={() => {
                onOpen(repository.path);
              }}
            >
              <span className="font-semibold">{repository.name}</span>
              <span className="truncate text-muted">{repository.path}</span>
            </button>
            <button
              type="button"
              aria-label={`Remove ${repository.name} from the recent list`}
              title="Remove from the list"
              className="flex size-5 items-center justify-center rounded-ui text-muted opacity-0 group-hover:opacity-100 hover:text-text focus-visible:opacity-100"
              onClick={() => {
                remove.mutate(repository.path);
              }}
            >
              <CloseIcon />
            </button>
          </li>
        ))}
      </ul>
    </section>
  );
}

function LastSession({ disabled }: { disabled: boolean }) {
  const previous = useQuery({ queryKey: queryKeys.previousTabs, queryFn: fetchPreviousTabs });
  const applyRestoredTabs = useApplyRestoredTabs();
  const restore = useMutation({ mutationFn: restorePreviousTabs, onSuccess: applyRestoredTabs });
  const tabs = previous.data?.tabs ?? [];

  if (tabs.length === 0) {
    return null;
  }

  return (
    <section aria-labelledby="last-session-heading" className="flex flex-col gap-2">
      <h2
        id="last-session-heading"
        className="text-small font-semibold tracking-[0.04em] text-muted uppercase"
      >
        Last session
      </h2>
      <button
        type="button"
        className={`${buttonClass} self-start`}
        disabled={disabled || restore.isPending}
        title={tabs.map((tab) => tab.path).join('\n')}
        onClick={() => {
          restore.mutate();
        }}
      >
        {tabs.length === 1 ? 'Reopen 1 tab' : `Reopen ${String(tabs.length)} tabs`}
      </button>
      <p className="truncate text-muted">{tabs.map((tab) => tab.name).join(', ')}</p>
      {restore.error !== null && <ErrorMessage error={restore.error} />}
    </section>
  );
}

/** Shown when no repository tab is active: open by folder dialog, typed path, recent list or drag and drop. */
export function StartPage() {
  const info = useQuery({ queryKey: queryKeys.appInfo, queryFn: fetchAppInfo });
  const open = useOpenRepository();
  const [path, setPath] = useState('');
  const [dropHint, setDropHint] = useState<string | null>(null);
  const pick = useMutation({
    mutationFn: pickFolder,
    onSuccess: (chosen) => {
      if (chosen !== null) {
        open.mutate({ path: chosen });
      }
    },
  });
  const busy = open.isPending || pick.isPending;
  const pathField = useRef<HTMLInputElement>(null);
  const location = useLocation();
  const navigate = useNavigate();
  const request = useMemo(() => startRequestOf(location.state), [location.state]);
  const canPickFolder = info.data?.canPickFolder;
  const handledLocation = useRef<string | null>(null);
  const { mutate: openPath } = open;
  const { mutate: pickAndOpen } = pick;

  useEffect(() => {
    if (request === null || canPickFolder === undefined || handledLocation.current === location.key) {
      return;
    }
    handledLocation.current = location.key;
    void navigate(location.pathname, { replace: true, state: null });
    if (request.kind === 'reopen') {
      openPath({ path: request.path, view: request.view, replace: true });
    } else if (canPickFolder) {
      pickAndOpen();
    } else {
      pathField.current?.focus();
    }
  }, [request, canPickFolder, location.key, location.pathname, navigate, openPath, pickAndOpen]);

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    const trimmed = path.trim();
    if (trimmed !== '') {
      open.mutate({ path: trimmed });
    }
  };

  const drop = (event: DragEvent) => {
    event.preventDefault();
    const [first] = droppedPaths(event.dataTransfer.getData('text/uri-list'));
    if (first === undefined) {
      setDropHint('The dropped item carries no folder path here. Use “Open folder…” or type the path.');
      return;
    }
    setDropHint(null);
    open.mutate({ path: first });
  };

  return (
    <main
      className="flex flex-1 justify-center overflow-y-auto bg-bg"
      onDragOver={(event) => {
        event.preventDefault();
      }}
      onDrop={drop}
    >
      <div className="flex w-full max-w-xl flex-col gap-4 px-6 py-12">
        <h1 className="text-lg font-semibold">Open a repository</h1>
        <p className="text-muted">Choose a folder inside a Git repository, or drop one here.</p>

        <div className="flex flex-col gap-2">
          {info.data?.canPickFolder === true && (
            <button
              type="button"
              className={`${buttonClass} self-start`}
              disabled={busy}
              onClick={() => {
                pick.mutate();
              }}
            >
              <FolderIcon />
              Open folder…
            </button>
          )}
          <form className="flex gap-2" onSubmit={submit}>
            <label className="sr-only" htmlFor="repository-path">
              Repository path
            </label>
            <input
              id="repository-path"
              ref={pathField}
              className="h-7 min-w-0 flex-1 rounded-ui border border-border bg-bg px-2 font-mono"
              placeholder="/path/to/repository"
              value={path}
              onChange={(event) => {
                setPath(event.target.value);
              }}
              spellCheck={false}
              autoComplete="off"
            />
            <button type="submit" className={buttonClass} disabled={busy || path.trim() === ''}>
              Open
            </button>
          </form>
        </div>

        {dropHint !== null && <p className="text-muted">{dropHint}</p>}
        {open.error !== null && <ErrorMessage error={open.error} />}
        {pick.error !== null && <ErrorMessage error={pick.error} />}

        <LastSession disabled={busy} />

        <RecentRepositories
          disabled={busy}
          onOpen={(recentPath) => {
            open.mutate({ path: recentPath });
          }}
        />
      </div>
    </main>
  );
}
