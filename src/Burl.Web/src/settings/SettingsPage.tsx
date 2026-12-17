import { useNavigate } from 'react-router';
import { CloseIcon } from '../ui/icons';
import { ShortcutSettings } from './ShortcutSettings';

/** Settings of the application (`/settings`). */
export function SettingsPage() {
  const navigate = useNavigate();
  return (
    <main className="flex flex-1 justify-center overflow-y-auto bg-bg">
      <div className="flex w-full max-w-3xl flex-col gap-4 px-6 py-8">
        <div className="flex items-center gap-2">
          <h1 className="flex-1 text-lg font-semibold">Settings</h1>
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
        <ShortcutSettings />
      </div>
    </main>
  );
}
