import { useQuery } from '@tanstack/react-query';
import { useEffect } from 'react';
import { fetchAppInfo, reportReady } from './api/appInfo';

export function App() {
  const info = useQuery({ queryKey: ['app-info'], queryFn: fetchAppInfo });
  const loaded = info.isSuccess;

  useEffect(() => {
    if (loaded) {
      void reportReady();
    }
  }, [loaded]);

  return (
    <main className="flex h-screen flex-col items-center justify-center gap-2 font-sans">
      <h1 className="text-3xl font-semibold">Burl</h1>
      {info.isPending && <p>Loading…</p>}
      {info.isError && <p role="alert">Cannot reach the Burl host: {info.error.message}</p>}
      {info.isSuccess && <p className="text-sm opacity-70">Version {info.data.version}</p>}
    </main>
  );
}
