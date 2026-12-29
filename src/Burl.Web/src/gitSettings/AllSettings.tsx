import { useId } from 'react';
import type { ListedSetting } from '../api/gitSettings';
import { visibleText } from '../ui/visibleText';
import { originTexts } from './settingTexts';

/** A repository has a few settings for every branch; more than this many take long to draw. */
const maxShown = 500;

const cellClass = 'border-t border-border px-2.5 py-1 align-top wrap-anywhere';

/** Everything that git reads, in its order and only to look at. */
export function AllSettings({
  settings,
  matches,
}: {
  settings: readonly ListedSetting[];
  matches: (setting: ListedSetting) => boolean;
}) {
  const id = useId();
  const last = new Map(settings.map((setting) => [setting.key, setting]));
  const found = settings.filter(matches);
  if (found.length === 0) {
    return null;
  }

  return (
    <section aria-labelledby={id} className="rounded-ui border border-border bg-panel">
      <h2 id={id} className="px-2.5 pt-2 pb-1.5 text-base font-semibold">
        All settings ({found.length.toLocaleString()})
      </h2>
      <table className="w-full table-fixed border-collapse">
        <colgroup>
          <col className="w-2/5" />
          <col className="w-1/4" />
          <col />
        </colgroup>
        <thead className="sr-only">
          <tr>
            <th scope="col">Setting</th>
            <th scope="col">Value</th>
            <th scope="col">Where it comes from</th>
          </tr>
        </thead>
        <tbody>
          {found.slice(0, maxShown).map((setting, index) => (
            <tr key={index}>
              <th scope="row" className={`${cellClass} text-left font-mono text-small font-normal`}>
                {visibleText(setting.key)}
              </th>
              <td className={`${cellClass} font-mono text-small`}>
                {setting.value === null ? (
                  '••••••••'
                ) : setting.isOverridden ? (
                  <s className="text-muted">{visibleText(setting.value)}</s>
                ) : (
                  visibleText(setting.value)
                )}
              </td>
              <td
                className={`${cellClass} text-small text-muted`}
                title={setting.file === null ? undefined : visibleText(setting.file)}
              >
                {originTexts[setting.origin]}
                {setting.isOverridden && `, ${replacedBy(setting, last.get(setting.key))}`}
                {setting.runsProgram && (
                  <span className="text-status-pending"> runs a command: only shown</span>
                )}
                {setting.value === null && <span className="text-status-pending"> secret: hidden</span>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {found.length > maxShown && (
        <p className="border-t border-border px-2.5 py-1.5 text-small text-muted">
          These are the first {maxShown}. Search to find the others.
        </p>
      )}
    </section>
  );
}

function replacedBy({ origin }: ListedSetting, winner: ListedSetting | undefined): string {
  return winner === undefined || winner.origin === origin
    ? 'replaced by a later one'
    : `replaced by ${originTexts[winner.origin].toLowerCase()}`;
}
