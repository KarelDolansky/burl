import type { EditableSettingName, ListedSetting, SettingOrigin, SettingValue } from '../api/gitSettings';
import { visibleText } from '../ui/visibleText';

interface SettingText {
  label: string;
  /** What the values mean; the others are shown as they are. */
  choices?: Readonly<Record<string, string>>;
  hint?: string;
  /** The hint is worth reading before the setting is used. */
  isNote?: boolean;
  /** The settings that git takes instead of this one, each for a part of what it is for. */
  stronger?: RegExp;
}

const yesOrNo = { true: 'Yes', false: 'No' };

export const settingTexts: Record<EditableSettingName, SettingText> = {
  UserName: { label: 'Name', stronger: /^(author|committer)\.name$/ },
  UserEmail: { label: 'E-mail', stronger: /^(author|committer)\.email$/ },
  CommitGpgSign: { label: 'Sign commits', choices: yesOrNo },
  TagGpgSign: { label: 'Sign tags', choices: yesOrNo },
  GpgFormat: { label: 'Kind of signature', choices: { openpgp: 'OpenPGP', ssh: 'SSH', x509: 'X.509' } },
  UserSigningKey: {
    label: 'Signing key',
    hint: 'The id of an OpenPGP or X.509 key, or the file with a public SSH key. Without it gpg looks for a key with your name and e-mail.',
  },
  PullRebase: {
    label: 'When both sides have new commits',
    choices: {
      false: 'Merge them',
      true: 'Rebase my commits',
      merges: 'Rebase my commits, keep merges',
    },
    hint: 'What a pull does. Burl asks while neither this nor the next one is set. It also asks when the next one is “Move my branch, never merge”, and this one does not count then.',
    stronger: /^branch\..+\.rebase$/,
  },
  PullFf: {
    label: 'When only the server has new commits',
    choices: {
      true: 'Move my branch',
      only: 'Move my branch, never merge',
      false: 'Make a merge commit',
    },
  },
  RebaseAutoStash: { label: 'Put local changes aside during a rebase', choices: yesOrNo },
  FetchPrune: {
    label: 'Forget branches deleted on the server',
    choices: yesOrNo,
    stronger: /^remote\..+\.prune$/,
  },
  PushDefault: {
    label: 'Branch that a push goes to',
    choices: {
      simple: 'Upstream, same name',
      current: 'Same name',
      upstream: 'Upstream, any name',
      nothing: 'None',
    },
    hint: 'For git in a terminal. Burl pushes to the upstream if it has the same name.',
  },
  PushAutoSetupRemote: {
    label: 'Set the upstream with the first push',
    choices: yesOrNo,
    hint: 'For git in a terminal. Burl always sets it.',
  },
  PushFollowTags: { label: 'Push annotated tags with their commits', choices: yesOrNo },
  InitDefaultBranch: { label: 'First branch of a new repository' },
  MergeConflictStyle: {
    label: 'What a conflict shows in the file',
    choices: {
      merge: 'Both sides',
      diff3: 'Both sides and the original',
      zdiff3: 'Both sides and the original, short',
    },
  },
  RerereEnabled: {
    label: 'Resolve a conflict again like the last time',
    choices: yesOrNo,
    hint: 'While this is not set, git does it only in a repository that has the folder rr-cache in its git directory.',
  },
  DiffAlgorithm: {
    label: 'How changes are compared',
    choices: { myers: 'Myers', minimal: 'Minimal', patience: 'Patience', histogram: 'Histogram' },
    hint: 'Burl uses Histogram while this is not set.',
  },
  CoreAutoCrlf: {
    label: 'Line endings',
    choices: {
      false: 'Keep as they are',
      input: 'Store LF, keep my files',
      true: 'Store LF, CRLF in my files',
    },
    hint: 'It counts from the next time that git writes or stages a file. Files that are already in the folder stay as they are.',
  },
  CoreFsync: {
    label: 'Write to the disk at once',
    choices: { all: 'Everything' },
    hint: 'Protects the repository when the power fails, also for git in the terminal. Burl does it by itself while this is not set.',
    isNote: true,
  },
  CoreLongPaths: {
    label: 'Paths longer than 260 characters',
    choices: yesOrNo,
    hint: 'For git in a terminal. Burl always allows them.',
  },
};

export const settingGroups: readonly { title: string; settings: readonly EditableSettingName[] }[] = [
  { title: 'Who you are', settings: ['UserName', 'UserEmail'] },
  { title: 'Signing', settings: ['CommitGpgSign', 'TagGpgSign', 'GpgFormat', 'UserSigningKey'] },
  {
    title: 'Pull and push',
    settings: [
      'PullRebase',
      'PullFf',
      'RebaseAutoStash',
      'FetchPrune',
      'PushDefault',
      'PushAutoSetupRemote',
      'PushFollowTags',
    ],
  },
  {
    title: 'Branches, merging and comparing',
    settings: ['InitDefaultBranch', 'MergeConflictStyle', 'RerereEnabled', 'DiffAlgorithm'],
  },
  { title: 'Files', settings: ['CoreAutoCrlf', 'CoreFsync', 'CoreLongPaths'] },
];

/** What the search finds a setting by, apart from its key and value: its group, label, hint and what the values mean. */
export function searchTexts(name: EditableSettingName): string[] {
  const { label, hint = '', choices = yesOrNo } = settingTexts[name];
  const group = settingGroups.find(({ settings }) => settings.includes(name))?.title ?? '';
  return [group, label, hint, ...(choices === yesOrNo ? [] : Object.values(choices))];
}

export const originTexts: Record<SettingOrigin, string> = {
  Default: 'default of git',
  System: 'System',
  AllRepositories: 'All repositories',
  Repository: 'This repository',
};

/** The settings that hold instead of one where they apply, such as that of one branch. */
export function strongerThan(name: EditableSettingName, all: readonly ListedSetting[]): ListedSetting[] {
  const { stronger } = settingTexts[name];
  return stronger === undefined
    ? []
    : all.filter(({ key, isOverridden }) => !isOverridden && stronger.test(key));
}

/** A value in words, or as it is when it is none of those that Burl offers. */
export function choiceText(name: EditableSettingName, value: string): string {
  return settingTexts[name].choices?.[value] ?? (value === '' ? '(empty)' : visibleText(value));
}

/** What is there while a setting is not set. */
export function notSetText(name: EditableSettingName, { value }: SettingValue): string {
  if (value === null) {
    return 'Not set';
  }
  const text = choiceText(name, value);
  return `Not set (git: ${settingTexts[name].choices === yesOrNo ? text.toLowerCase() : text})`;
}
