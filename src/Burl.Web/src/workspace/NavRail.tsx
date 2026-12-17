import { useEffect } from 'react';
import { NavLink, useNavigate } from 'react-router';
import { ChangesIcon, HistoryIcon } from '../ui/icons';

interface View {
  path: string;
  label: string;
  icon: React.ReactNode;
}

const views: View[] = [
  { path: 'changes', label: 'Changes', icon: <ChangesIcon /> },
  { path: 'history', label: 'History', icon: <HistoryIcon /> },
];

/** Icon rail of the repository views; `Ctrl+1` … switch between them. */
export function NavRail({ repoId }: { repoId: string }) {
  const navigate = useNavigate();

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (!event.ctrlKey || event.altKey || event.shiftKey || event.metaKey) {
        return;
      }
      const view = views[Number(event.key) - 1];
      if (view !== undefined) {
        event.preventDefault();
        void navigate(`/repo/${repoId}/${view.path}`);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [navigate, repoId]);

  return (
    <nav
      aria-label="Views"
      className="flex w-nav shrink-0 flex-col items-center gap-1 border-r border-border bg-panel-2 py-1"
    >
      {views.map((view, index) => (
        <NavLink
          key={view.path}
          to={`/repo/${repoId}/${view.path}`}
          aria-label={view.label}
          title={`${view.label} (Ctrl+${String(index + 1)})`}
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
