import type { CommitSummary, GitRef, RefKind } from '../api/history';

export type RevisionOption =
  | { kind: 'ref'; ref: GitRef }
  | { kind: 'commit'; commit: CommitSummary }
  | { kind: 'expression'; expression: string };

/** Tells the options of the picker apart, whatever their order. */
export function revisionOptionKey(option: RevisionOption): string {
  switch (option.kind) {
    case 'ref':
      return option.ref.fullName;
    case 'commit':
      return option.commit.id;
    case 'expression':
      return 'expression';
  }
}

export interface RevisionSection {
  title: string;
  options: RevisionOption[];
  /** Matches left out of the section. */
  hidden: number;
}

const sectionLimit = 100;

const refSections: { kind: RefKind; title: string }[] = [
  { kind: 'Branch', title: 'Branches' },
  { kind: 'RemoteBranch', title: 'Remote branches' },
  { kind: 'Tag', title: 'Tags' },
];

function limit(title: string, options: RevisionOption[]): RevisionSection {
  return {
    title,
    options: options.slice(0, sectionLimit),
    hidden: Math.max(0, options.length - sectionLimit),
  };
}

/** The picker's sections for the filter text: matching refs by kind, matching commits, and the text as a revision. */
export function pickerSections(
  refs: readonly GitRef[],
  commits: readonly CommitSummary[],
  filter: string,
  commitsTitle: string,
): RevisionSection[] {
  const text = filter.trim().toLowerCase();
  const sections = refSections.map(({ kind, title }) =>
    limit(
      title,
      refs
        .filter((ref) => ref.kind === kind && ref.name.toLowerCase().includes(text))
        .map((ref): RevisionOption => ({ kind: 'ref', ref })),
    ),
  );
  sections.push(
    limit(
      commitsTitle,
      commits
        .filter(
          (commit) =>
            commit.id.startsWith(text) ||
            commit.subject.toLowerCase().includes(text) ||
            commit.authorName.toLowerCase().includes(text),
        )
        .map((commit): RevisionOption => ({ kind: 'commit', commit })),
    ),
  );
  if (text !== '' && !refs.some((ref) => ref.name.toLowerCase() === text)) {
    sections.push({
      title: 'Revision',
      options: [{ kind: 'expression', expression: filter.trim() }],
      hidden: 0,
    });
  }
  return sections.filter((section) => section.options.length > 0);
}
