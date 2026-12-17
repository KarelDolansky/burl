import { Navigate, type RouteObject } from 'react-router';
import { ChangesView } from '../changes/ChangesView';
import { HistoryView } from '../history/HistoryView';
import { SettingsPage } from '../settings/SettingsPage';
import { StartPage } from '../shell/StartPage';
import { Workspace } from '../workspace/Workspace';
import { AppLayout } from './AppLayout';

/** URL routes (plan 4.7): every view of a repository has a URL, so forwarding a command is a navigation. */
export const routes: RouteObject[] = [
  {
    element: <AppLayout />,
    children: [
      { index: true, element: <StartPage /> },
      { path: 'settings', element: <SettingsPage /> },
      {
        path: 'repo/:repoId',
        element: <Workspace />,
        children: [
          { index: true, element: <Navigate to="changes" replace /> },
          { path: 'changes', element: <ChangesView /> },
          { path: 'history', element: <HistoryView /> },
        ],
      },
      { path: '*', element: <Navigate to="/" replace /> },
    ],
  },
];
