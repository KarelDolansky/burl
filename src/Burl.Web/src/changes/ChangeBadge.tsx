import { badgeLetter, type ChangeType } from './changeGroups';

const colours: Partial<Record<ChangeType, string>> = {
  Modified: 'border-mod-strong bg-mod-bg',
  TypeChanged: 'border-mod-strong bg-mod-bg',
  Added: 'border-add-strong bg-add-bg',
  Untracked: 'border-add-strong bg-add-bg',
  Copied: 'border-add-strong bg-add-bg',
  Deleted: 'border-del-strong bg-del-bg',
};

const titles: Record<ChangeType, string> = {
  Modified: 'Modified',
  TypeChanged: 'Type changed',
  Added: 'Added',
  Deleted: 'Deleted',
  Renamed: 'Renamed',
  Copied: 'Copied',
  Conflict: 'Conflict',
  Untracked: 'Untracked',
};

/** 18 px change badge (docs/design.md): M/A/D in the diff colours, R and U neutral. */
export function ChangeBadge({ type }: { type: ChangeType }) {
  return (
    <span
      title={titles[type]}
      className={`flex size-[18px] shrink-0 items-center justify-center rounded-ui border font-mono text-[11px] font-bold ${
        colours[type] ?? 'border-border bg-panel-2 text-muted'
      }`}
    >
      {badgeLetter(type)}
    </span>
  );
}
