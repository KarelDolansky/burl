import { describe, expect, it } from 'vitest';
import { relativeTime } from './relativeTime';

const now = new Date(2026, 11, 17, 12, 0, 0);

function ago(milliseconds: number): Date {
  return new Date(now.getTime() - milliseconds);
}

describe('relativeTime', () => {
  it('rounds down to the largest whole unit', () => {
    expect(relativeTime(ago(30_000), now)).toBe('just now');
    expect(relativeTime(ago(5 * 60_000 + 59_000), now)).toBe('5m ago');
    expect(relativeTime(ago(3 * 3_600_000), now)).toBe('3h ago');
    expect(relativeTime(ago(2 * 86_400_000), now)).toBe('2d ago');
  });

  it('counts calendar months and years for older dates', () => {
    expect(relativeTime(new Date(2026, 10, 2), now)).toBe('1mo ago');
    expect(relativeTime(new Date(2026, 1, 1), now)).toBe('10mo ago');
    expect(relativeTime(new Date(2024, 5, 1), now)).toBe('2y ago');
  });

  it('treats a date up to a day ahead as now', () => {
    expect(relativeTime(ago(-60_000), now)).toBe('just now');
    expect(relativeTime(ago(-23 * 3_600_000), now)).toBe('just now');
  });

  it('names a date in the future', () => {
    expect(relativeTime(ago(-3 * 86_400_000), now)).toBe('in 3d');
    expect(relativeTime(new Date(2027, 1, 20), now)).toBe('in 2mo');
    expect(relativeTime(new Date(2100, 0, 1), now)).toBe('in 73y');
  });
});
