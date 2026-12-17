import { useState } from 'react';
import { createBrowserRouter } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { routes } from './app/routes';
import { EditBuffersProvider } from './edit/EditBuffersProvider';

export function App() {
  const [router] = useState(() => createBrowserRouter(routes));
  return (
    <EditBuffersProvider>
      <RouterProvider router={router} />
    </EditBuffersProvider>
  );
}
