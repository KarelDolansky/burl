const minute = 60_000;
const hour = 60 * minute;
const day = 24 * hour;

/**
 * Short age of a date: `just now`, `5m ago`, `3h ago`, `2d ago`, `4mo ago`, `2y ago`. Clocks of two computers differ
 * by a little, so only a date more than a day ahead is called one: `in 3d`, `in 4mo`, `in 2y`.
 */
export function relativeTime(date: Date, now: Date): string {
  const elapsed = now.getTime() - date.getTime();
  if (elapsed <= -day) {
    return `in ${relativeTime(now, date).replace(' ago', '')}`;
  }
  if (elapsed < minute) {
    return 'just now';
  }
  if (elapsed < hour) {
    return `${String(Math.floor(elapsed / minute))}m ago`;
  }
  if (elapsed < day) {
    return `${String(Math.floor(elapsed / hour))}h ago`;
  }
  if (elapsed < 30 * day) {
    return `${String(Math.floor(elapsed / day))}d ago`;
  }
  const months = (now.getFullYear() - date.getFullYear()) * 12 + now.getMonth() - date.getMonth();
  return months < 12 ? `${String(Math.max(1, months))}mo ago` : `${String(Math.floor(months / 12))}y ago`;
}

const absolute = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

/** Date and time in the user's locale. */
export function absoluteTime(date: Date): string {
  return absolute.format(date);
}
