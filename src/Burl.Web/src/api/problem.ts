import type { components } from './schema';

type CommandSetting = components['schemas']['CommandSetting'];
type DiscardResult = components['schemas']['DiscardResult'];
type HeadChoices = components['schemas']['HeadChoices'];

/** What a forced push would take away from the remote branch. */
export interface ReplacedCommits {
  count: number;
  /** The newest of them, newest first. */
  latest: readonly { id: string; author: string; subject: string }[];
  /** The two branches have no commit in common. */
  isWholeBranch: boolean;
}

/** RFC 9457 problem details as the Burl host writes them; extensions depend on the type. */
export interface Problem {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  command?: string;
  exitCode?: number;
  standardError?: string;
  /** `git-command-failed`: git came upon a damaged object. */
  isDamaged?: boolean;
  repositoryPath?: string;
  safeDirectoryCommand?: string;
  /** `writes-not-allowed`: the programs the repository defines. */
  commandSettings?: CommandSetting[];
  writeCommandSettings?: CommandSetting[];
  /** `commit-refused`, `git-refused`, `files-not-written`, `contents-not-downloaded`, `filter-failed`, `changes-put-aside`, `checkout-hook-failed`, `operation-stopped`, `revert-not-committed`, `branch-not-merged`, remote failures: git's or a hook's explanation; `refs-damaged`, `config-damaged`: what to run or to write into the file. */
  output?: string;
  /** `branch-not-merged`: the branch that was not deleted; `upstream-missing`, `push-rejected`, `pull-not-fast-forward`: the branch to push or pull; `head-unreadable`: the current branch, or null when HEAD is detached. */
  branch?: string | null;
  /** `head-unreadable`: the name in other letter case that git has the branch under, or null when that is not the cause. */
  stored?: string | null;
  /** `head-damaged`: what the HEAD of the repository in `repositoryPath` can have named. */
  choices?: HeadChoices;
  /** `branch-not-merged`: the last commit of the branch; `changes-put-aside`: the stash with the changes; `commits-left-behind`: the last of them. */
  commit?: string;
  /** `commits-left-behind`: how many commits no branch or tag has, or null when git could not tell. */
  count?: number | null;
  /** `upstream-missing`: the upstream with another name (`remote/branch`), or null when there is none. */
  upstream?: string | null;
  /** `commit-published`: a remote branch that contains the commit, or may contain it because git cannot read the branch. */
  remoteBranch?: string;
  isUnreadable?: boolean;
  /** `push-rejected`: `fetch-first`, `non-fast-forward`, `stale-info`, `not-integrated`, `remote-rejected` or `other`. */
  reason?: string;
  /** `push-rejected` as `non-fast-forward`: the commits that forcing it would delete, or null when git cannot tell. */
  replaced?: ReplacedCommits | null;
  /** `discard-undo-conflict`, `discard-files-changed`: the files that changed since or during the discard; `conflicts-unresolved`, `files-in-the-way`, `marked-files-changed`, `stash-files-in-the-way`, `files-held`, `names-too-long`, `local-changes-in-the-way`: the files to deal with first; `contents-damaged`: the files whose contents git cannot read; `binary-as-text`: binary files that `.gitattributes` calls text; `always-changed`: files that git takes for changed whatever they have; `renamed-in-case`: files whose new names differ from the tracked ones only in letter case; `filtered-away`: files that a stash would bring back without what a filter leaves out; `names-collide`: files whose names are the same on this file system; `staged-otherwise`: such binary files, repositories inside this one, and files that were left out because their names are the same on this file system; `objects-damaged`, `operation-damaged`: files of the repository itself. */
  paths?: string[];
  /** `checkout-hook-failed` of a discard: what was discarded although the hook failed. */
  discarded?: DiscardResult;
  /** `discard-too-large`: the size of the files and the limit of one copy. */
  totalBytes?: number;
  maxBytes?: number;
  /** `disk-full`: what git may need, and what is free. */
  neededBytes?: number;
  freeBytes?: number;
  /** `github-rate-limited`: when GitHub's rate limit resets (ISO 8601). */
  until?: string;
}

/** A failed API call. `kind` is the last segment of the problem type (`not-a-repository`, `git-command-failed` …). */
export class ApiError extends Error {
  readonly status: number;
  readonly problem: Problem | undefined;

  constructor(operation: string, status: number, problem: Problem | undefined) {
    super(problem?.detail ?? problem?.title ?? `${operation} failed with HTTP ${String(status)}`);
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
  }

  get kind(): string | undefined {
    return this.problem?.type?.split('/').pop();
  }
}

function isProblem(value: unknown): value is Problem {
  return typeof value === 'object' && value !== null;
}

interface FetchResult<T> {
  data?: T;
  error?: unknown;
  response: Response;
}

/** Returns the body of a successful call; throws {@link ApiError} with the problem details otherwise. */
export function unwrap<T>(operation: string, result: FetchResult<T>): T {
  if (result.response.ok && result.data !== undefined) {
    return result.data;
  }
  throw new ApiError(operation, result.response.status, isProblem(result.error) ? result.error : undefined);
}

/** Like {@link unwrap} for calls that answer 204 No Content. */
export function ensureOk(operation: string, result: { error?: unknown; response: Response }): void {
  if (!result.response.ok) {
    throw new ApiError(operation, result.response.status, isProblem(result.error) ? result.error : undefined);
  }
}
