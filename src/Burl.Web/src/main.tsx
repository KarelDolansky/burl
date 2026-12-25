import { QueryClientProvider } from '@tanstack/react-query';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { createQueryClient } from './api/queryClient';
import { App } from './App';
import { guardDrops } from './app/dropGuard';
import { refreshGitHubOnReturn } from './github/gitHubQuery';
import './index.css';

const root = document.getElementById('root');
if (root === null) {
  throw new Error('Missing #root element');
}

guardDrops(window);

const queryClient = createQueryClient();
refreshGitHubOnReturn(queryClient, window);

createRoot(root).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <App />
    </QueryClientProvider>
  </StrictMode>,
);
