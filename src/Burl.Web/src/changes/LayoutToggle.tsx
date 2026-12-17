import { usePreferences } from '../app/usePreferences';

/** Switches change lists between a flat list and a directory tree; the choice is a shared preference. */
export function LayoutToggle() {
  const { preferences, update } = usePreferences();
  if (preferences === undefined) {
    return null;
  }
  const tree = preferences.changeListLayout === 'Tree';
  return (
    <button
      type="button"
      aria-pressed={tree}
      title={tree ? 'Show as a flat list' : 'Group by directory'}
      className={`h-5 rounded-ui border px-1.5 ${tree ? 'border-accent bg-select text-text' : 'border-border text-muted hover:bg-hover'}`}
      onClick={() => {
        update({ changeListLayout: tree ? 'Flat' : 'Tree' });
      }}
    >
      Tree
    </button>
  );
}
