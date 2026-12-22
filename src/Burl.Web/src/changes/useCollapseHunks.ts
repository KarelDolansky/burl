import { useState } from 'react';
import type { Hunk } from '../api/repositories';

/**
 * The hunks that say which unchanged lines of an edited file are collapsed. They stay the same while the user types,
 * so nothing folds or unfolds around the cursor. Something else that changes (`disk`: the hunks of the file on disk,
 * `layout`: the settings of the view) needs hunks of the text as it is now: null until `edited` has them.
 */
export function useCollapseHunks(
  disk: Hunk[],
  /** The edit in progress and its hunks, once they describe its current text; null without unsaved changes. */
  edit: { hunks: Hunk[] | null } | null,
  layout: string,
): Hunk[] | null {
  const [basis, setBasis] = useState<{ disk: Hunk[]; layout: string; hunks: Hunk[] } | null>(null);
  const valid = basis !== null && basis.disk === disk && basis.layout === layout;
  if (valid && (edit !== null || basis.hunks === disk)) {
    return basis.hunks;
  }
  const hunks = edit === null ? disk : edit.hunks;
  if (hunks !== null) {
    setBasis({ disk, layout, hunks });
  }
  return hunks;
}
