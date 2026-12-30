import { useNavigate } from 'react-router';
import { gitSettingsPath } from '../gitSettings/gitSettingsPath';
import { AppVersion } from '../shell/AppVersion';
import { CloseIcon } from '../ui/icons';
import { EditorSettingsForm } from './EditorSettingsForm';
import { settingsButtonClass, SettingsSection } from './fields';
import { GitHubSettings } from './GitHubSettings';
import { PreferenceSettings } from './PreferenceSettings';
import { RecentSettings } from './RecentSettings';
import { ShortcutSettings } from './ShortcutSettings';
import { WindowSettings } from './WindowSettings';

/**
 * Settings of the application (`/settings`). Burl restores the window's size and position at start without a setting,
 * except on Wayland.
 * Favourite branches are marked in the branch tree of the History view.
 */
export function SettingsPage() {
  const navigate = useNavigate();
  return (
    <main className="flex flex-1 justify-center overflow-y-auto bg-bg">
      <div className="flex w-full max-w-3xl flex-col gap-8 px-6 py-8">
        <div className="flex items-center gap-2">
          <h1 className="flex-1 text-lg font-semibold">Settings</h1>
          <AppVersion />
          <button
            type="button"
            aria-label="Close the settings"
            title="Close"
            className="flex size-7 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
            onClick={() => {
              void navigate(-1);
            }}
          >
            <CloseIcon />
          </button>
        </div>
        <PreferenceSettings />
        <WindowSettings />
        <EditorSettingsForm />
        <RecentSettings />
        <GitSection />
        <GitHubSettings />
        <ShortcutSettings />
      </div>
    </main>
  );
}

function GitSection() {
  const navigate = useNavigate();
  return (
    <SettingsSection title="Git">
      <p className="text-small text-muted">
        Your name and e-mail, signing, pulling, line endings and everything else in the config files of git,
        for all repositories or for one.
      </p>
      <div>
        <button
          type="button"
          className={settingsButtonClass}
          onClick={() => {
            void navigate(gitSettingsPath(null));
          }}
        >
          Git settings…
        </button>
      </div>
    </SettingsSection>
  );
}
