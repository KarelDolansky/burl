import { useQuery } from '@tanstack/react-query';
import { fetchAppInfo } from '../api/appInfo';
import { queryKeys } from '../api/queryKeys';
import { usePreferences } from '../app/usePreferences';
import { SettingsGroup } from './fields';
import { checkboxSetting } from './settingItems';

/** Whether the window comes back to its monitor on Wayland; elsewhere it always does. */
export function WindowSettings() {
  const info = useQuery({ queryKey: queryKeys.appInfo, queryFn: fetchAppInfo });
  const { preferences, update } = usePreferences();
  if (info.data?.isOnWayland !== true || preferences === undefined) {
    return null;
  }
  return (
    <SettingsGroup
      title="Window"
      settings={[
        checkboxSetting({
          label: 'Remember the monitor',
          words: 'screen display',
          checked: preferences.rememberMonitor,
          hint: 'Wayland does not tell applications where their window is. With this on, Burl opens through X11 from the next start and comes back to its monitor and position. Text can be blurred on a monitor with a fractional scale.',
          onChange: (rememberMonitor) => {
            update({ rememberMonitor });
          },
        }),
      ]}
    />
  );
}
