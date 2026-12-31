import { CountBadge } from '../ui/CountBadge';

/** Ahead/behind of a local branch against its upstream, or "gone" when the upstream no longer exists. */
export function TrackingBadge({
  ahead,
  behind,
  gone,
  upstream,
}: {
  ahead: number;
  behind: number;
  gone: boolean;
  upstream: string;
}) {
  if (gone) {
    return (
      <span title={`The upstream ${upstream} no longer exists`} className="shrink-0 text-small text-muted">
        gone
      </span>
    );
  }
  if (ahead === 0 && behind === 0) {
    return null;
  }
  return (
    <CountBadge title={`${String(ahead)} ahead, ${String(behind)} behind ${upstream}`}>
      {ahead > 0 && `↑${String(ahead)}`}
      {ahead > 0 && behind > 0 && ' '}
      {behind > 0 && `↓${String(behind)}`}
    </CountBadge>
  );
}
