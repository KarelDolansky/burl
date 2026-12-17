import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { Link, NavLink, useMatch, useNavigate } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { closeRepository, listRepositories, type RepositoryInfo } from '../api/repositories';
import type { ThemePreference } from '../api/settings';
import { nextTheme } from '../app/theme';
import { usePreferences } from '../app/usePreferences';
import { repositoryName } from '../app/paths';
import { UnsavedChangesDialog } from '../edit/UnsavedChangesDialog';
import { useDirtyPaths, useEditBuffers } from '../edit/useEditBuffers';
import { useTabSession, useTabViews } from '../tabs/useTabSession';
import { AppIcon, CloseIcon, MonitorIcon, MoonIcon, PlusIcon, SunIcon } from '../ui/icons';

const themeLabels: Record<ThemePreference, string> = {
  System: 'Theme: follow the system',
  Light: 'Theme: light',
  Dark: 'Theme: dark',
};

function ThemeButton() {
  const { preferences, update } = usePreferences();
  const theme = preferences?.theme ?? 'System';
  const label = themeLabels[theme];

  return (
    <button
      type="button"
      className="flex size-7 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
      title={`${label} (click to change)`}
      aria-label={label}
      disabled={preferences === undefined}
      onClick={() => {
        update({ theme: nextTheme(theme) });
      }}
    >
      {theme === 'System' ? <MonitorIcon /> : theme === 'Light' ? <SunIcon /> : <MoonIcon />}
    </button>
  );
}

function RepositoryTab({ repository, onClose }: { repository: RepositoryInfo; onClose: () => void }) {
  const directory = repository.workingTree ?? repository.gitDirectory;
  const name = repositoryName(directory);
  const isActive = useMatch(`/repo/${repository.id}/*`) !== null;
  const unsaved = useDirtyPaths(repository.id).size > 0;
  const view = useTabViews().get(repository.id) ?? 'changes';
  return (
    <li
      className={`flex h-[28px] items-center gap-1 rounded-t-ui pr-1 ${
        isActive ? 'bg-panel font-semibold text-text' : 'text-muted hover:bg-hover hover:text-text'
      }`}
    >
      <Link
        to={`/repo/${repository.id}/${view}`}
        title={directory}
        aria-current={isActive ? 'page' : undefined}
        className="flex h-full max-w-48 items-center truncate rounded-t-ui pl-3"
      >
        {unsaved && (
          <span aria-label="Unsaved changes" title="Unsaved changes" className="mr-1 text-accent">
            ●
          </span>
        )}
        {name}
      </Link>
      <button
        type="button"
        aria-label={`Close ${name}`}
        title="Close"
        className="flex size-5 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
        onClick={onClose}
      >
        <CloseIcon />
      </button>
    </li>
  );
}

/** Title bar: app icon, one tab per open repository, a tab to open another, and the theme switch. */
export function TitleBar() {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const active = useMatch('/repo/:repoId/*')?.params.repoId;
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const buffers = useEditBuffers();
  const session = useTabSession();
  const [closing, setClosing] = useState<RepositoryInfo | null>(null);
  const close = useMutation({
    mutationFn: closeRepository,
    onSuccess: async (_, repoId) => {
      buffers.forget(repoId);
      session.forget(repoId);
      queryClient.removeQueries({ queryKey: queryKeys.repository(repoId) });
      const remaining = (repositories.data ?? []).filter((repository) => repository.id !== repoId);
      await queryClient.invalidateQueries({ queryKey: queryKeys.repositories });
      if (repoId === active) {
        const next = remaining.at(-1);
        await navigate(next === undefined ? '/' : `/repo/${next.id}/${session.view(next.id) ?? 'changes'}`);
      }
    },
  });

  return (
    <header className="flex h-[34px] shrink-0 items-end gap-1 border-b border-border bg-titlebar px-2">
      <span className="flex h-full items-center pr-2">
        <AppIcon />
      </span>
      <nav aria-label="Repositories" className="flex min-w-0 flex-1 items-end">
        <ul className="flex min-w-0 items-end gap-0.5 overflow-x-auto">
          {repositories.data?.map((repository) => (
            <RepositoryTab
              key={repository.id}
              repository={repository}
              onClose={() => {
                if (buffers.dirtyPaths(repository.id).size > 0) {
                  setClosing(repository);
                } else {
                  close.mutate(repository.id);
                }
              }}
            />
          ))}
        </ul>
        <NavLink
          to="/"
          end
          aria-label="Open a repository"
          title="Open a repository"
          className={({ isActive }) =>
            `mb-0.5 ml-1 flex size-7 items-center justify-center rounded-ui ${
              isActive ? 'bg-panel text-text' : 'text-muted hover:bg-hover hover:text-text'
            }`
          }
        >
          <PlusIcon />
        </NavLink>
      </nav>
      <div className="flex h-full items-center">
        <ThemeButton />
      </div>
      {closing !== null && (
        <UnsavedChangesDialog
          files={[...buffers.dirtyPaths(closing.id)].map((path) => ({
            repoId: closing.id,
            path,
            label: path,
          }))}
          action={`Close ${repositoryName(closing.workingTree ?? closing.gitDirectory)}`}
          onProceed={() => {
            setClosing(null);
            close.mutate(closing.id);
          }}
          onCancel={() => {
            setClosing(null);
          }}
        />
      )}
    </header>
  );
}
