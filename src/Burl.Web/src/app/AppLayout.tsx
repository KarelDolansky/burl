import { useQuery } from '@tanstack/react-query';
import { useEffect } from 'react';
import { Outlet } from 'react-router';
import { fetchAppInfo, reportReady } from '../api/appInfo';
import { queryKeys } from '../api/queryKeys';
import { fetchSettings } from '../api/settings';
import { QuitGuard } from '../edit/QuitGuard';
import { GlobalCommands } from '../keyboard/GlobalCommands';
import { KeyboardProvider } from '../keyboard/KeyboardProvider';
import { useShortcutOverrides } from '../keyboard/useShortcutOverrides';
import { CommandPalette } from '../palette/CommandPalette';
import { DamagedFilesNotice } from '../shell/DamagedFilesNotice';
import { TitleBar } from '../shell/TitleBar';
import { UpdateBanner } from '../shell/UpdateBanner';
import { RestoreNotice } from '../tabs/RestoreNotice';
import { useTabPersistence } from '../tabs/useTabPersistence';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { preloadEditorViews, whenIdle } from './editorViews';
import { applyTheme } from './theme';
import { useLaunchRequests } from './useLaunchRequests';

const editorPreloadTimeoutMs = 2000;

/** Window frame: title bar with tabs above the active route. Reports readiness to the host once rendered. */
export function AppLayout() {
  const info = useQuery({ queryKey: queryKeys.appInfo, queryFn: fetchAppInfo });
  const settings = useQuery({ queryKey: queryKeys.settings, queryFn: fetchSettings });
  const launch = useLaunchRequests();
  const { overrides } = useShortcutOverrides();
  useTabPersistence();
  const loaded = info.isSuccess;
  const theme = settings.data?.preferences.theme;
  const darkTheme = settings.data?.preferences.darkTheme;

  useEffect(() => {
    if (loaded) {
      void reportReady();
    }
  }, [loaded]);

  useEffect(() => (loaded ? whenIdle(preloadEditorViews, editorPreloadTimeoutMs) : undefined), [loaded]);

  useEffect(() => {
    if (theme !== undefined && darkTheme !== undefined) {
      applyTheme(theme, darkTheme);
    }
  }, [theme, darkTheme]);

  if (info.isError) {
    return (
      <main className="flex h-full items-center justify-center p-6">
        <ErrorMessage error={new Error(`Cannot reach the Burl host: ${info.error.message}`)} />
      </main>
    );
  }

  return (
    <KeyboardProvider overrides={overrides}>
      <div className="flex h-full flex-col">
        <GlobalCommands />
        <CommandPalette />
        <TitleBar />
        <QuitGuard />
        <UpdateBanner />
        <DamagedFilesNotice />
        <RestoreNotice />
        {launch.errors.map((error, index) => (
          <DismissibleError
            key={index}
            error={error}
            onDismiss={() => {
              launch.dismiss(error);
            }}
          />
        ))}
        <Outlet />
      </div>
    </KeyboardProvider>
  );
}
