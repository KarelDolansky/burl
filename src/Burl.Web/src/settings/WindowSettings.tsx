import { useQuery } from '@tanstack/react-query';
import { fetchAppInfo } from '../api/appInfo';
import { queryKeys } from '../api/queryKeys';
import { usePreferences } from '../app/usePreferences';
import { CheckboxField, SettingsSection } from './fields';

/** Whether the window comes back to its monitor on Wayland; elsewhere it always does. */
export function WindowSettings() {
  const info = useQuery({ queryKey: queryKeys.appInfo, queryFn: fetchAppInfo });
  const { preferences, update } = usePreferences();
  if (info.data?.isOnWayland !== true || preferences === undefined) {
    return null;
  }
  return (
    <SettingsSection title="Window">
      <CheckboxField
        label="Remember the monitor"
        checked={preferences.rememberMonitor}
        hint="Wayland does not tell applications where their window is. With this on, Burl opens through X11 from the next start and comes back to its monitor and position. Text can be blurred on a monitor with a fractional scale."
        onChange={(rememberMonitor) => {
          update({ rememberMonitor });
        }}
      />
    </SettingsSection>
  );
}
