import { useIsMutating, useQuery } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router';
import type {
  EditableSettingName,
  EditableSettingState,
  ListedSetting,
  SettingsOverview,
} from '../api/gitSettings';
import { queryKeys } from '../api/queryKeys';
import { listRepositories, type RepositoryInfo } from '../api/repositories';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { ErrorMessage } from '../ui/ErrorMessage';
import { CloseIcon } from '../ui/icons';
import { visibleText } from '../ui/visibleText';
import { AllSettings } from './AllSettings';
import { ChangeNotice, type LastChange } from './ChangeNotice';
import { gitSettingsQuery } from './gitSettingsQuery';
import { ScopeSwitch } from './ScopeSwitch';
import { SettingRow } from './SettingRow';
import { choiceText, settingGroups, settingTexts, strongerThan } from './settingTexts';
import { gitSettingWriteKey, useGitSettingWrite } from './useGitSettingWrite';

/** Whether a setting has every word of a search in one of its texts. */
function searcher(search: string): (...texts: (string | null)[]) => boolean {
  const words = search.toLowerCase().split(/\s+/);
  return (...texts) => {
    const all = texts.join('\n').toLowerCase();
    return words.every((word) => all.includes(word));
  };
}

/**
 * The settings of git (`/git-settings`), for all repositories of the user or, with `?repo=`, as they hold in an open
 * one. `scope=all` keeps the repository at hand while the settings for all are shown.
 */
export function GitSettingsPage() {
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const [search, setSearch] = useState('');
  const searchField = useRef<HTMLInputElement>(null);
  const [lastChanges, setLastChanges] = useState<Readonly<Record<string, LastChange | null>>>({});
  const isWriting = useIsMutating({ mutationKey: gitSettingWriteKey }) > 0;

  if (repositories.data === undefined && repositories.error === null) {
    return null;
  }

  const open = repositories.data ?? [];
  const asked = open.find((repository) => repository.id === params.get('repo'));
  const shown = params.get('scope') === 'all' ? undefined : asked;
  const scope = shown?.id ?? 'all';
  const askedScope = params.get('scope') ?? params.get('repo') ?? 'all';
  return (
    <main className="flex min-h-0 flex-1 flex-col items-center bg-bg">
      <div className="flex w-full max-w-4xl flex-col gap-3 px-6 pt-8 pb-3">
        <div className="flex items-center gap-3">
          <h1 className="flex-1 text-lg font-semibold">Git settings</h1>
          <ScopeSwitch
            repositories={open}
            candidate={asked ?? (open.length === 1 ? open[0] : undefined)}
            shown={shown}
            disabled={isWriting}
            onChange={(next) => {
              setParams(
                next !== undefined
                  ? { repo: next.id }
                  : asked === undefined
                    ? {}
                    : { repo: asked.id, scope: 'all' },
                { replace: true },
              );
            }}
          />
          <button
            type="button"
            aria-label="Close the git settings"
            title="Close"
            className="flex size-7 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
            onClick={() => {
              void navigate(-1);
            }}
          >
            <CloseIcon />
          </button>
        </div>
        <input
          ref={searchField}
          type="search"
          aria-label="Search the settings"
          placeholder="Search the settings…"
          className="h-7 rounded-ui border border-border bg-bg px-2"
          value={search}
          onChange={(event) => {
            setSearch(event.target.value);
          }}
        />
        {repositories.error !== null && <ErrorMessage error={repositories.error} />}
      </div>
      {(repositories.data !== undefined || scope === askedScope) && (
        <Settings
          key={scope}
          repository={shown}
          search={search}
          last={lastChanges[scope] ?? null}
          onLastChange={(change) => {
            setLastChanges((changes) => ({ ...changes, [scope]: change }));
            if (change === null) {
              searchField.current?.focus();
            }
          }}
        />
      )}
    </main>
  );
}

function Settings({
  repository,
  search,
  last,
  onLastChange,
}: {
  repository: RepositoryInfo | undefined;
  search: string;
  last: LastChange | null;
  /** Another change can be undone now, or none any more. */
  onLastChange: (change: LastChange | null) => void;
}) {
  const repoId = repository?.id ?? null;
  const settings = useQuery(gitSettingsQuery(repoId));
  const [drafts, setDrafts] = useState<Partial<Record<EditableSettingName, string | null>>>({});
  const draft = (name: EditableSettingName, value: string | null) => {
    setDrafts((all) => ({ ...all, [name]: value }));
  };
  const write = useGitSettingWrite(repoId, (written, changed) => {
    const change = 'changes' in written ? written.changes[0] : undefined;
    if (change === undefined) {
      onLastChange(null);
      return;
    }
    draft(change.name, null);
    if (changed?.id != null) {
      onLastChange({ id: changed.id, change, lostComments: changed.lostComments });
    }
  });
  const overview = settings.data;
  const writtenName =
    write.variables !== undefined && 'changes' in write.variables
      ? write.variables.changes[0]?.name
      : undefined;
  const failedName = write.error === null ? undefined : writtenName;
  // A change that waits for the answer about trust is not over yet.
  const isBusy = write.isPending || write.trustRequest !== null;

  return (
    <>
      {last !== null && (
        <ChangeNotice
          last={last}
          pending={isBusy}
          isUndoing={isBusy && writtenName === undefined}
          error={failedName === undefined ? write.error : null}
          onUndo={() => {
            write.mutate({ undo: last.id });
          }}
          onDismiss={() => {
            onLastChange(null);
          }}
        />
      )}
      <div className="flex w-full flex-1 justify-center overflow-y-auto">
        <div className="flex h-fit w-full max-w-4xl flex-col gap-4 px-6 pb-8">
          {settings.error !== null && <ErrorMessage error={settings.error} />}
          {overview !== undefined && (
            <>
              <Where overview={overview} repository={repository} />
              <Overview
                overview={overview}
                search={search}
                kept={isBusy ? writtenName : failedName}
                row={(state) => (
                  <SettingRow
                    key={state.name}
                    state={state}
                    stronger={strongerThan(state.name, overview.all)}
                    file={overview.file}
                    disabled={isBusy}
                    isWritten={isBusy && writtenName === state.name}
                    error={failedName === state.name ? write.error : null}
                    draft={drafts[state.name] ?? null}
                    onDraft={(value) => {
                      draft(state.name, value);
                    }}
                    onChange={(value) => {
                      write.mutate({ changes: [{ name: state.name, value }] });
                    }}
                    onDismissError={write.reset}
                  />
                )}
              />
            </>
          )}
        </div>
      </div>
      {repoId !== null && write.trustRequest !== null && (
        <WriteTrustDialog
          repoId={repoId}
          settings={write.trustRequest}
          onCancel={write.reset}
          onTrusted={() => {
            if (write.variables !== undefined) {
              write.mutate(write.variables);
            }
          }}
        />
      )}
    </>
  );
}

/** Which file a change goes to, or why there is none. */
function Where({
  overview,
  repository,
}: {
  overview: SettingsOverview;
  repository: RepositoryInfo | undefined;
}) {
  return (
    <p className="text-small text-muted">
      {overview.file !== null ? (
        <>
          Changes go to <code className="font-mono">{visibleText(overview.file)}</code>. Burl keeps the
          earlier file for a while.
        </>
      ) : repository === undefined ? (
        'Burl only shows the settings, because there is no home directory where git looks for your config file.'
      ) : (
        'Burl only shows the settings, because the repository is on a server.'
      )}
    </p>
  );
}

function Overview({
  overview,
  search,
  kept,
  row,
}: {
  overview: SettingsOverview;
  search: string;
  /** Shown also when the search does not find it: it is being written, or it says why that has failed. */
  kept: EditableSettingName | undefined;
  row: (state: EditableSettingState) => React.ReactNode;
}) {
  const isFound = searcher(search);
  const matches = ({ name, key, current }: EditableSettingState) => {
    const { label, hint } = settingTexts[name];
    const value = current.value === null ? null : choiceText(name, current.value);
    return isFound(label, key, current.value, value, hint ?? null);
  };
  const isListed = ({ key, value }: ListedSetting) => isFound(key, value);
  const groups = settingGroups
    .map(({ title, settings }) => ({
      title,
      states: overview.editable.filter(
        (state) => settings.includes(state.name) && (state.name === kept || matches(state)),
      ),
    }))
    .filter(({ states }) => states.length > 0);

  return (
    <>
      {groups.map(({ title, states }) => (
        <section key={title} aria-label={title} className="rounded-ui border border-border bg-panel">
          <h2 className="px-2.5 pt-2 pb-1.5 text-base font-semibold">{title}</h2>
          {states.map(row)}
        </section>
      ))}
      <AllSettings settings={overview.all} matches={isListed} />
      {groups.length === 0 && !overview.all.some(isListed) && (
        <p className="text-muted">No setting has “{search.trim()}”.</p>
      )}
    </>
  );
}
