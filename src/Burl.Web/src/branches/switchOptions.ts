import type { GitRef } from '../api/history';
import { localNameOf } from './branchRows';

export type SwitchOption =
  | { kind: 'branch'; ref: GitRef }
  /** A remote branch without a local one; choosing it creates `name`, which tracks it. */
  | { kind: 'remote'; ref: GitRef; name: string }
  /** A new branch at HEAD, named by the text typed in. */
  | { kind: 'create'; name: string };

export interface SwitchSection {
  title: string;
  options: SwitchOption[];
}

function newestFirst(a: GitRef, b: GitRef): number {
  return Date.parse(b.tip.committedAt) - Date.parse(a.tip.committedAt) || a.name.localeCompare(b.name);
}

/**
 * What the branch switcher offers for the text typed in: the other local branches, then the remote branches without
 * a local one, both with the newest commit first, then a new branch. The text is the start of its name.
 */
export function switchSections(refs: readonly GitRef[], filter: string): SwitchSection[] {
  const text = filter.trim();
  const matches = (ref: GitRef) => ref.name.toLowerCase().includes(text.toLowerCase());
  const branches = refs.filter((ref) => ref.kind === 'Branch');
  const localNames = new Set(branches.map((ref) => ref.name));
  const tracked = new Set(branches.flatMap((ref) => ref.upstream ?? []));
  const sections: SwitchSection[] = [
    {
      title: 'Branches',
      options: branches
        .filter((ref) => !ref.isHead && matches(ref))
        .sort(newestFirst)
        .map((ref) => ({ kind: 'branch', ref })),
    },
    {
      title: 'Remote branches',
      options: refs
        .filter(
          (ref) =>
            ref.kind === 'RemoteBranch' &&
            !tracked.has(ref.name) &&
            !localNames.has(localNameOf(ref.name)) &&
            matches(ref),
        )
        .sort(newestFirst)
        .map((ref) => ({ kind: 'remote', ref, name: localNameOf(ref.name) })),
    },
    {
      title: 'New branch',
      options: localNames.has(text) ? [] : [{ kind: 'create', name: text }],
    },
  ];
  return sections.filter((section) => section.options.length > 0);
}
