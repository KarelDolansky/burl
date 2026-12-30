import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { gitSettingsPath } from '../gitSettings/gitSettingsPath';
import { searchTexts, settingGroups, settingTexts } from '../gitSettings/settingTexts';
import { AppVersion } from '../shell/AppVersion';
import { CloseIcon } from '../ui/icons';
import { searcher } from '../ui/searcher';
import { useScrollToTop } from '../ui/useScrollToTop';
import { EditorSettingsForm } from './EditorSettingsForm';
import { settingsButtonClass, SettingsSection } from './fields';
import { GitHubSettings } from './GitHubSettings';
import { PreferenceSettings } from './PreferenceSettings';
import { RecentSettings } from './RecentSettings';
import { SettingsSearchField } from './SettingsSearchField';
import { SettingsSearchContext, useSettingsSearch } from './settingsSearch';
import { ShortcutSettings } from './ShortcutSettings';
import { WindowSettings } from './WindowSettings';

/**
 * Settings of the application (`/settings`). Burl restores the window's size and position at start without a setting,
 * except on Wayland.
 * Favourite branches are marked in the branch tree of the History view.
 */
export function SettingsPage() {
  const navigate = useNavigate();
  const { key } = useLocation();
  const [search, setSearch] = useState('');
  const searchField = useRef<HTMLInputElement>(null);
  const scroller = useScrollToTop<HTMLDivElement>(search);
  const isFound = searcher(search);
  const wanted = search.trim();

  // Also when the settings are asked for while they are open.
  useEffect(() => {
    searchField.current?.focus();
    searchField.current?.select();
  }, [key]);

  return (
    <main className="flex min-h-0 flex-1 flex-col items-center bg-bg">
      <div className="flex w-full max-w-3xl flex-col gap-3 px-6 pt-8 pb-3">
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
        <SettingsSearchField ref={searchField} search={search} onSearch={setSearch} />
      </div>
      <div ref={scroller} className="flex w-full flex-1 justify-center overflow-y-auto">
        <div className="h-fit w-full max-w-3xl px-6 pt-3 pb-8">
          <SettingsSearchContext value={isFound}>
            <div className="peer flex flex-col gap-8">
              <PreferenceSettings />
              <WindowSettings />
              <EditorSettingsForm />
              <RecentSettings />
              <GitSection search={wanted} />
              <GitHubSettings />
              <ShortcutSettings />
            </div>
          </SettingsSearchContext>
          {wanted !== '' && (
            <div className="hidden flex-col items-start gap-3 peer-empty:flex">
              <p className="text-muted">No setting of Burl has “{wanted}”.</p>
              <GitSettingsButton search={wanted}>Search the git settings…</GitSettingsButton>
            </div>
          )}
        </div>
      </div>
    </main>
  );
}

const gitTitle = 'Git settings';
const gitText =
  'Your name and e-mail, signing, pulling, line endings and everything else in the config files of git, for all repositories or for one.';

/** The way to the settings of git; it takes the search along when it finds some of them there too. */
function GitSection({ search }: { search: string }) {
  const isFound = useSettingsSearch();
  const found = isFound(gitTitle)
    ? []
    : settingGroups.flatMap(({ settings }) => settings).filter((name) => isFound(...searchTexts(name)));
  return (
    <SettingsSection title="Git" words={[gitTitle, gitText, ...found.flatMap(searchTexts)]}>
      <p className="text-small text-muted">{gitText}</p>
      {found.length > 0 && <p>Found there: {found.map((name) => settingTexts[name].label).join(', ')}</p>}
      <GitSettingsButton search={found.length > 0 ? search : ''}>Git settings…</GitSettingsButton>
    </SettingsSection>
  );
}

function GitSettingsButton({ search, children }: { search: string; children: ReactNode }) {
  const navigate = useNavigate();
  return (
    <div>
      <button
        type="button"
        className={settingsButtonClass}
        onClick={() => {
          void navigate(gitSettingsPath(null, search));
        }}
      >
        {children}
      </button>
    </div>
  );
}
