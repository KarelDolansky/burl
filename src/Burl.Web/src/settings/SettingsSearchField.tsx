import type { Ref } from 'react';

/** The search above the settings, of Burl and of git. */
export function SettingsSearchField({
  ref,
  search,
  onSearch,
}: {
  ref: Ref<HTMLInputElement>;
  search: string;
  onSearch: (search: string) => void;
}) {
  return (
    <input
      ref={ref}
      type="search"
      aria-label="Search the settings"
      placeholder="Search the settings…"
      className="h-7 rounded-ui border border-border bg-bg px-2"
      value={search}
      onChange={(event) => {
        onSearch(event.target.value);
      }}
    />
  );
}
