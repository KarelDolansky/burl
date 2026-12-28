import type { ReplacedCommits } from '../api/problem';
import { ChoiceDialog, type Choice } from '../ui/ChoiceDialog';
import { visibleText } from '../ui/visibleText';
import type { RemoteOperations, RemoteQuestion } from './useRemoteOperations';

type PushRejectedQuestion = Extract<RemoteQuestion, { kind: 'push-rejected' }>;

function commits(count: number): string {
  return count === 1 ? '1 commit' : `${String(count)} commits`;
}

function explain({ reason, branch, replaced }: PushRejectedQuestion): string {
  switch (reason) {
    case 'stale-info':
      return `The remote branch of ${branch} has moved since the last fetch. Fetch and look at it before forcing the push again.`;
    case 'fetch-first':
      return `The remote branch has commits ${branch} does not have, and they are not here yet. Pull them, or fetch them to look at them first.`;
    case 'not-integrated':
      return `The remote branch has commits that ${branch} never had, for example those of someone else. Burl does not replace them: pull them first.`;
    default:
      return replaced?.isWholeBranch === true
        ? `${branch} has no commit in common with the remote branch.`
        : `The remote branch has commits ${branch} does not have. Pull them first, or force the push to replace them; it is refused if the remote branch moved since the last fetch.`;
  }
}

/** What a forced push deletes from the remote branch. */
function ReplacedList({ replaced }: { replaced: ReplacedCommits }) {
  const more = replaced.count - replaced.latest.length;
  return (
    <>
      <p className="font-semibold">
        {replaced.isWholeBranch
          ? `A forced push deletes the whole history of the remote branch, ${commits(replaced.count)}:`
          : `A forced push deletes ${commits(replaced.count)} from the remote branch:`}
      </p>
      <ul className="max-h-60 overflow-auto" aria-label="Commits that a forced push deletes">
        {replaced.latest.map((commit) => (
          <li key={commit.id} className="flex gap-2">
            <span className="shrink-0 font-mono text-small text-muted">{commit.id.slice(0, 7)}</span>
            <span className="min-w-0 flex-1 truncate">{visibleText(commit.subject)}</span>
            <span className="max-w-[40%] shrink-0 truncate text-muted">{visibleText(commit.author)}</span>
          </li>
        ))}
        {more > 0 && <li className="text-muted">and {commits(more)} before</li>}
      </ul>
    </>
  );
}

/** Asks how to go on after the remote refused a push. Forcing is offered only when it is known what it deletes. */
export function PushRejectedDialog({
  question,
  remote,
}: {
  question: PushRejectedQuestion;
  remote: RemoteOperations;
}) {
  const { reason, branch, replaced } = question;
  const pull: Choice = {
    label: 'Pull',
    onSelect: () => {
      remote.pull({ branch });
    },
  };
  const fetch: Choice = { label: 'Fetch', onSelect: remote.fetch };
  const force: Choice = {
    label: 'Force push',
    destructive: true,
    onSelect: () => {
      remote.push({ remote: question.remote, forceWithLease: true, branch });
    },
  };
  const choices: Partial<Record<string, readonly Choice[]>> = {
    'stale-info': [fetch],
    'fetch-first': [pull, fetch],
    'not-integrated': [pull],
  };

  return (
    <ChoiceDialog
      title="Push rejected"
      choices={choices[reason] ?? [pull, force]}
      onCancel={remote.dismissQuestion}
    >
      <p>{explain(question)}</p>
      {replaced !== null ? (
        <ReplacedList replaced={replaced} />
      ) : (
        question.output !== '' && (
          <pre className="max-h-40 overflow-auto font-mono text-small whitespace-pre-wrap">
            {question.output}
          </pre>
        )
      )}
    </ChoiceDialog>
  );
}
