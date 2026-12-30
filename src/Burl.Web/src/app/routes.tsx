import { Navigate, type RouteObject } from 'react-router';
import { BranchesView } from '../branches/BranchesView';
import { ChangesView } from '../changes/ChangesView';
import { CompareView } from '../compare/CompareView';
import { DifftoolPage } from '../difftool/DifftoolPage';
import { FilesView } from '../files/FilesView';
import { GitSettingsPage } from '../gitSettings/GitSettingsPage';
import { HistoryView } from '../history/HistoryView';
import { PullRequestsView } from '../pullRequests/PullRequestsView';
import { SettingsPage } from '../settings/SettingsPage';
import { StartPage } from '../shell/StartPage';
import { StashesView } from '../stashes/StashesView';
import { Workspace } from '../workspace/Workspace';
import { AppLayout } from './AppLayout';

/** URL routes: every view of a repository has a URL, so forwarding a command is a navigation. */
export const routes: RouteObject[] = [
  { path: 'difftool', element: <DifftoolPage /> },
  {
    element: <AppLayout />,
    children: [
      { index: true, element: <StartPage /> },
      { path: 'settings', element: <SettingsPage /> },
      { path: 'git-settings', element: <GitSettingsPage /> },
      {
        path: 'repo/:repoId',
        element: <Workspace />,
        children: [
          { index: true, element: <Navigate to="changes" replace /> },
          { path: 'changes', element: <ChangesView /> },
          { path: 'history', element: <HistoryView /> },
          { path: 'files', element: <FilesView /> },
          { path: 'branches', element: <BranchesView /> },
          { path: 'stashes', element: <StashesView /> },
          { path: 'compare', element: <CompareView /> },
          { path: 'pull-requests', element: <PullRequestsView /> },
          { path: '*', element: <Navigate to="../changes" replace /> },
        ],
      },
      { path: '*', element: <Navigate to="/" replace /> },
    ],
  },
];
