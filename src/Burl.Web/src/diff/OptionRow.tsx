import type { ReactNode } from 'react';

/** A labelled control in the options menu of the diff viewer. */
export function OptionRow({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex items-center gap-2 text-small">
      <span className="w-[6.4em] shrink-0 text-muted">{label}</span>
      {children}
    </div>
  );
}
