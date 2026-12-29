import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router';
import type { EditableSettingState, ListedSetting, SettingsOverview } from '../api/gitSettings';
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
import { choiceText, settingGroups, settingTexts } from './settingTexts';
import { useGitSettingWrite } from './useGitSettingWrite';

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

  if (repositories.data === undefined) {
    return null;
  }

  const open = repositories.data;
  const asked = open.find((repository) => repository.id === params.get('repo'));
  const shown = params.get('scope') === 'all' ? undefined : asked;
  return (
    <main className="flex min-h-0 flex-1 flex-col items-center bg-bg">
      <div className="flex w-full max-w-4xl flex-col gap-3 px-6 pt-8 pb-3">
        <div className="flex items-center gap-3">
          <h1 className="flex-1 text-lg font-semibold">Git settings</h1>
          <ScopeSwitch
            repositories={open}
            candidate={asked ?? (open.length === 1 ? open[0] : undefined)}
            shown={shown}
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
          type="search"
          aria-label="Search the settings"
          placeholder="Search the settings…"
          className="h-7 rounded-ui border border-border bg-bg px-2"
          value={search}
          onChange={(event) => {
            setSearch(event.target.value);
          }}
        />
      </div>
      <Settings key={shown?.id ?? 'all'} repository={shown} search={search} />
    </main>
  );
}

function Settings({ repository, search }: { repository: RepositoryInfo | undefined; search: string }) {
  const repoId = repository?.id ?? null;
  const settings = useQuery(gitSettingsQuery(repoId));
  const [last, setLast] = useState<LastChange | null>(null);
  const write = useGitSettingWrite(repoId, (written, changed) => {
    const change = 'changes' in written ? written.changes[0] : undefined;
    setLast(
      change === undefined || changed?.id == null
        ? null
        : { id: changed.id, change, lostComments: changed.lostComments },
    );
  });
  const overview = settings.data;
  const failed = write.error === null ? undefined : write.variables;
  const failedName = failed !== undefined && 'changes' in failed ? failed.changes[0]?.name : undefined;

  return (
    <>
      {last !== null && (
        <ChangeNotice
          last={last}
          pending={write.isPending}
          error={failed !== undefined && 'undo' in failed ? write.error : null}
          onUndo={() => {
            write.mutate({ undo: last.id });
          }}
          onDismiss={() => {
            setLast(null);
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
                row={(state) => (
                  <SettingRow
                    key={state.name}
                    state={state}
                    file={overview.file}
                    disabled={write.isPending}
                    error={failedName === state.name ? write.error : null}
                    onChange={(value, onWritten) => {
                      write.mutate({ changes: [{ name: state.name, value }] }, { onSuccess: onWritten });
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
  row,
}: {
  overview: SettingsOverview;
  search: string;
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
      states: overview.editable.filter((state) => settings.includes(state.name) && matches(state)),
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
