import { useState } from 'react';
import { createBrowserRouter } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { routes } from './app/routes';
import { EditBuffersProvider } from './edit/EditBuffersProvider';
import { TabSessionProvider } from './tabs/TabSessionProvider';

export function App() {
  const [router] = useState(() => createBrowserRouter(routes));
  return (
    <EditBuffersProvider>
      <TabSessionProvider>
        <RouterProvider router={router} />
      </TabSessionProvider>
    </EditBuffersProvider>
  );
}
