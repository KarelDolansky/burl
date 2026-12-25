import { useLayoutEffect, type RefObject } from 'react';
import { NavLink, useLocation, useNavigate } from 'react-router';
import type { CommandId } from '../keyboard/commands';
import { useCommand, useKeymap } from '../keyboard/useCommand';
import { useRepositoryState } from '../app/useRepositoryState';
import { useGitHub } from '../github/useGitHub';
import {
  BranchesIcon,
  ChangesIcon,
  CompareIcon,
  FilesIcon,
  HistoryIcon,
  PullRequestIcon,
  StashesIcon,
} from '../ui/icons';
import { focusView, focusViewState } from './viewFocus';

interface View {
  path: string;
  label: string;
  command: CommandId;
  icon: React.ReactNode;
}

const views: View[] = [
  { path: 'changes', label: 'Changes', command: 'view.changes', icon: <ChangesIcon /> },
  { path: 'history', label: 'History', command: 'view.history', icon: <HistoryIcon /> },
  { path: 'files', label: 'Files', command: 'view.files', icon: <FilesIcon /> },
  { path: 'branches', label: 'Branches', command: 'view.branches', icon: <BranchesIcon /> },
  { path: 'stashes', label: 'Stashes', command: 'view.stashes', icon: <StashesIcon /> },
  { path: 'compare', label: 'Compare', command: 'view.compare', icon: <CompareIcon /> },
];

/** Shown only for a repository with a remote on github.com. */
const pullRequestsView: View = {
  path: 'pull-requests',
  label: 'Pull requests',
  command: 'view.pullRequests',
  icon: <PullRequestIcon />,
};

/** The query string each view was left with. */
type LeftViews = Readonly<Record<string, string>>;

const noViews: LeftViews = {};

/**
 * Icon rail of the repository views; their shortcuts (`Ctrl+1` … by default) switch between them and move the focus
 * into the view. A view comes back as it was left, with its filters and selection; the icon of the open view clears
 * them. Pull requests appear for a repository on GitHub.
 */
export function NavRail({
  repoId,
  main,
}: {
  repoId: string;
  /** The element that holds the open view. */
  main: RefObject<HTMLElement | null>;
}) {
  const navigate = useNavigate();
  const { pathname, search } = useLocation();
  const [left, setLeft] = useRepositoryState(repoId, 'views.left', noViews);
  const prefix = `/repo/${repoId}/`;
  const open = pathname.startsWith(prefix) ? pathname.slice(prefix.length) : null;
  useLayoutEffect(() => {
    if (open !== null) {
      setLeft((current) => (current[open] === search ? current : { ...current, [open]: search }));
    }
  }, [open, search, setLeft]);
  const keymap = useKeymap();
  const openView = (path: string) => {
    if (path !== open) {
      void navigate(`${prefix}${path}${left[path] ?? ''}`, { state: focusViewState });
    } else if (main.current !== null) {
      focusView(main.current);
    }
  };
  useCommand('view.changes', () => {
    openView('changes');
  });
  useCommand('view.history', () => {
    openView('history');
  });
  useCommand('view.files', () => {
    openView('files');
  });
  useCommand('view.branches', () => {
    openView('branches');
  });
  useCommand('view.stashes', () => {
    openView('stashes');
  });
  useCommand('view.compare', () => {
    openView('compare');
  });
  useCommand('view.pullRequests', () => {
    openView('pull-requests');
  });
  const onGitHub = useGitHub(repoId).repository !== null;

  return (
    <nav
      aria-label="Views"
      className="flex w-nav shrink-0 flex-col items-center gap-1 border-r border-border bg-panel-2 py-1"
    >
      {(onGitHub ? [...views, pullRequestsView] : views).map((view) => (
        <NavLink
          key={view.path}
          to={`${prefix}${view.path}${view.path === open ? '' : (left[view.path] ?? '')}`}
          aria-label={view.label}
          title={keymap.describe(view.label, view.command)}
          className={({ isActive }) =>
            `flex size-8 items-center justify-center rounded-ui ${
              isActive ? 'bg-select text-text' : 'text-muted hover:bg-hover hover:text-text'
            }`
          }
        >
          {view.icon}
        </NavLink>
      ))}
    </nav>
  );
}
