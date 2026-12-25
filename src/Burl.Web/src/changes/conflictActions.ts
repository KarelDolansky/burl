import type { ConflictSide } from '../api/operations';
import type { ChangeItem, ConflictKind } from './changeGroups';

const missingSide: Partial<Record<ConflictKind, ConflictSide>> = {
  DeletedByUs: 'Head',
  AddedByThem: 'Head',
  DeletedByThem: 'Incoming',
  AddedByUs: 'Incoming',
};

export const submoduleConflict =
  'HEAD and the incoming version use different commits of this submodule. Check out the one to keep in it, then mark it as resolved.';

export interface SideAction {
  label: string;
  /** That side has no file: using its version deletes the one in the working tree. */
  deletes: boolean;
  /** Why the version cannot be used, or null. */
  blocker: string | null;
}

/** What using one side's version does to a conflicted file. */
export function sideAction(item: ChangeItem, side: ConflictSide): SideAction {
  const deletes = item.conflict !== undefined && missingSide[item.conflict] === side;
  const owner = side === 'Head' ? 'HEAD' : 'the incoming version';
  return {
    label: deletes
      ? `Delete the file as in ${owner}`
      : side === 'Head'
        ? "Use HEAD's version"
        : 'Use the incoming version',
    deletes,
    blocker:
      item.conflict === 'BothDeleted'
        ? 'Neither version has the file: mark it as resolved.'
        : item.isSubmodule === true
          ? submoduleConflict
          : null,
  };
}

/** What the two sides did to a conflicted file. */
export function describeConflict(item: ChangeItem): string {
  if (item.isSubmodule === true) {
    return submoduleConflict;
  }
  switch (item.conflict) {
    case 'DeletedByUs':
      return 'HEAD deleted this file, the incoming version changed it.';
    case 'DeletedByThem':
      return 'The incoming version deleted this file, HEAD changed it.';
    case 'AddedByUs':
      return 'Only HEAD has this file.';
    case 'AddedByThem':
      return 'Only the incoming version has this file.';
    case 'BothDeleted':
      return 'HEAD and the incoming version both deleted or renamed this file.';
    case 'BothAdded':
      return 'HEAD and the incoming version both added this file.';
    default:
      return 'HEAD and the incoming version both changed this file.';
  }
}
