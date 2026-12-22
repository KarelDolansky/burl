import { NavLink, useNavigate } from 'react-router';
import type { CommandId } from '../keyboard/commands';
import { useCommand, useKeymap } from '../keyboard/useCommand';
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

/**
 * Icon rail of the repository views; their shortcuts (`Ctrl+1` … by default) switch between them. Pull requests appear
 * for a repository on GitHub.
 */
export function NavRail({ repoId }: { repoId: string }) {
  const navigate = useNavigate();
  const keymap = useKeymap();
  useCommand('view.changes', () => {
    void navigate(`/repo/${repoId}/changes`);
  });
  useCommand('view.history', () => {
    void navigate(`/repo/${repoId}/history`);
  });
  useCommand('view.files', () => {
    void navigate(`/repo/${repoId}/files`);
  });
  useCommand('view.branches', () => {
    void navigate(`/repo/${repoId}/branches`);
  });
  useCommand('view.stashes', () => {
    void navigate(`/repo/${repoId}/stashes`);
  });
  useCommand('view.compare', () => {
    void navigate(`/repo/${repoId}/compare`);
  });
  useCommand('view.pullRequests', () => {
    void navigate(`/repo/${repoId}/pull-requests`);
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
          to={`/repo/${repoId}/${view.path}`}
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
