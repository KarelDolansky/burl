import type { SettingOrigin } from '../api/gitSettings';
import { originTexts } from './settingTexts';

/** Says which config a value comes from; that of the repository stands out. */
export function OriginBadge({ origin }: { origin: SettingOrigin }) {
  if (origin === 'Default') {
    return <span>{originTexts.Default}</span>;
  }
  return (
    <span
      className={`shrink-0 rounded-full border px-1.5 text-text ${origin === 'Repository' ? 'border-transparent bg-select' : 'border-border'}`}
    >
      {originTexts[origin]}
    </span>
  );
}
