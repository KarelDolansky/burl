import { useState } from 'react';
import { createBrowserRouter } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { RepositoryStatesProvider } from './app/RepositoryStatesProvider';
import { routes } from './app/routes';
import { EditBuffersProvider } from './edit/EditBuffersProvider';
import { TabSessionProvider } from './tabs/TabSessionProvider';

export function App() {
  const [router] = useState(() => createBrowserRouter(routes));
  return (
    <EditBuffersProvider>
      <RepositoryStatesProvider>
        <TabSessionProvider>
          <RouterProvider router={router} useTransitions={false} />
        </TabSessionProvider>
      </RepositoryStatesProvider>
    </EditBuffersProvider>
  );
}
