import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useMemo, useRef, useState, type DragEvent, type SyntheticEvent } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { fetchAppInfo, pickFolder } from '../api/appInfo';
import { fetchPreviousTabs, restorePreviousTabs } from '../api/appState';
import { queryKeys } from '../api/queryKeys';
import {
  fetchSettings,
  removeRecentRepository,
  removeSavedRepository,
  saveRepository,
  type RecentRepository,
  type Settings,
} from '../api/settings';
import { droppedPaths, serverOf } from '../app/paths';
import { useOpenRepository } from '../app/useOpenRepository';
import { useApplyRestoredTabs } from '../tabs/useApplyRestoredTabs';
import { ErrorMessage } from '../ui/ErrorMessage';
import { CloseIcon, FolderIcon } from '../ui/icons';
import { CloneDialog } from './CloneDialog';
import { NewRepositoryDialog } from './NewRepositoryDialog';
import { startRequestOf, startState } from './startRequest';

const buttonClass =
  'flex h-7 items-center gap-2 rounded-ui border border-border bg-panel-2 px-3 hover:bg-hover disabled:opacity-50';

function RepositoryList({
  id,
  title,
  entries,
  disabled,
  onOpen,
  onRemove,
  saved,
  onSave,
}: {
  id: string;
  title: string;
  entries: readonly RecentRepository[];
  disabled: boolean;
  onOpen: (path: string) => void;
  onRemove: (path: string) => void;
  /** Paths already saved; with `onSave`, the other entries offer to be saved. */
  saved?: ReadonlySet<string>;
  onSave?: (path: string) => void;
}) {
  if (entries.length === 0) {
    return null;
  }

  return (
    <section aria-labelledby={`${id}-heading`} className="flex flex-col gap-1">
      <h2 id={`${id}-heading`} className="text-small font-semibold tracking-[0.04em] text-muted uppercase">
        {title}
      </h2>
      <ul className="flex flex-col">
        {entries.map((repository) => (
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
            {onSave !== undefined && saved?.has(repository.path) !== true && (
              <button
                type="button"
                aria-label={`Save ${repository.name}`}
                title="Save in the list of repositories"
                className="flex h-5 items-center rounded-ui px-1 text-small text-muted opacity-0 group-hover:opacity-100 hover:text-text focus-visible:opacity-100"
                onClick={() => {
                  onSave(repository.path);
                }}
              >
                Save
              </button>
            )}
            <button
              type="button"
              aria-label={`Remove ${repository.name} from the ${title.toLowerCase()} list`}
              title="Remove from the list"
              className="flex size-5 items-center justify-center rounded-ui text-muted opacity-0 group-hover:opacity-100 hover:text-text focus-visible:opacity-100"
              onClick={() => {
                onRemove(repository.path);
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

/** The servers of saved and recent repositories; choosing one starts a location on it in the path field. */
function Servers({
  locations,
  onChoose,
}: {
  locations: readonly string[];
  onChoose: (prefix: string) => void;
}) {
  const servers = [
    ...new Map(
      locations.flatMap((location) => {
        const server = serverOf(location);
        return server === null ? [] : [[server.server, server.prefix] as const];
      }),
    ),
  ];
  if (servers.length === 0) {
    return null;
  }

  return (
    <section aria-labelledby="servers-heading" className="flex flex-col gap-1">
      <h2 id="servers-heading" className="text-small font-semibold tracking-[0.04em] text-muted uppercase">
        Servers
      </h2>
      <ul className="flex flex-wrap gap-2">
        {servers.map(([server, prefix]) => (
          <li key={server}>
            <button
              type="button"
              className={buttonClass}
              title={`Open another repository on ${server}`}
              onClick={() => {
                onChoose(prefix);
              }}
            >
              {server}
            </button>
          </li>
        ))}
      </ul>
    </section>
  );
}

function RepositoryLists({
  disabled,
  onOpen,
  onChooseServer,
}: {
  disabled: boolean;
  onOpen: (path: string) => void;
  onChooseServer: (prefix: string) => void;
}) {
  const queryClient = useQueryClient();
  const settings = useQuery({ queryKey: queryKeys.settings, queryFn: fetchSettings });
  const onSuccess = (updated: Settings) => {
    queryClient.setQueryData(queryKeys.settings, updated);
  };
  const removeRecent = useMutation({ mutationFn: removeRecentRepository, onSuccess });
  const save = useMutation({ mutationFn: saveRepository, onSuccess });
  const unsave = useMutation({ mutationFn: removeSavedRepository, onSuccess });
  const recent = settings.data?.recentRepositories ?? [];
  const saved = settings.data?.savedRepositories ?? [];
  const savedPaths = new Set(saved.map((repository) => repository.path));
  const error = removeRecent.error ?? save.error ?? unsave.error;

  return (
    <>
      <Servers
        locations={[...saved, ...recent].map((repository) => repository.path)}
        onChoose={onChooseServer}
      />
      {error !== null && <ErrorMessage error={error} />}
      <RepositoryList
        id="saved"
        title="Saved"
        entries={saved}
        disabled={disabled}
        onOpen={onOpen}
        onRemove={(path) => {
          unsave.mutate(path);
        }}
      />
      <RepositoryList
        id="recent"
        title="Recent"
        entries={recent}
        disabled={disabled}
        onOpen={onOpen}
        onRemove={(path) => {
          removeRecent.mutate(path);
        }}
        saved={savedPaths}
        onSave={(path) => {
          save.mutate(path);
        }}
      />
    </>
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

/**
 * Shown when no repository tab is active: open by folder dialog, typed path or location on a server, saved and recent
 * lists, or drag and drop; or clone or create one. The navigation state says which of the two dialogs is shown.
 */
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
  const showDialog = (kind: 'clone' | 'create') => {
    void navigate(location.pathname, { replace: true, state: startState({ kind }) });
  };
  const closeDialog = () => {
    void navigate(location.pathname, { replace: true, state: null });
  };
  const openCreated = (created: string) => {
    closeDialog();
    open.mutate({ path: created });
  };

  useEffect(() => {
    if (request === null || request.kind === 'clone' || request.kind === 'create') {
      return;
    }
    if (canPickFolder === undefined || handledLocation.current === location.key) {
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
        <p className="text-muted">
          Choose a folder inside a Git repository, or drop one here. A repository on a server opens read-only
          over SSH: type <code className="font-mono">host:/path</code> or{' '}
          <code className="font-mono">ssh://host/path</code>.
        </p>

        <div className="flex flex-col gap-2">
          <div className="flex flex-wrap gap-2">
            {canPickFolder === true && (
              <button
                type="button"
                className={buttonClass}
                disabled={busy}
                onClick={() => {
                  pick.mutate();
                }}
              >
                <FolderIcon />
                Open folder…
              </button>
            )}
            <button
              type="button"
              className={buttonClass}
              disabled={busy}
              onClick={() => {
                showDialog('clone');
              }}
            >
              Clone…
            </button>
            <button
              type="button"
              className={buttonClass}
              disabled={busy}
              onClick={() => {
                showDialog('create');
              }}
            >
              New repository…
            </button>
          </div>
          <form className="flex gap-2" onSubmit={submit}>
            <label className="sr-only" htmlFor="repository-path">
              Repository path
            </label>
            <input
              id="repository-path"
              ref={pathField}
              className="h-7 min-w-0 flex-1 rounded-ui border border-border bg-bg px-2 font-mono"
              placeholder="/path/to/repository or host:/path/to/repository"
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

        <RepositoryLists
          disabled={busy}
          onOpen={(listedPath) => {
            open.mutate({ path: listedPath });
          }}
          onChooseServer={(prefix) => {
            setPath(prefix);
            pathField.current?.focus();
          }}
        />
      </div>
      {request?.kind === 'clone' && (
        <CloneDialog canPickFolder={canPickFolder === true} onCloned={openCreated} onCancel={closeDialog} />
      )}
      {request?.kind === 'create' && (
        <NewRepositoryDialog
          canPickFolder={canPickFolder === true}
          onCreated={openCreated}
          onCancel={closeDialog}
        />
      )}
    </main>
  );
}
