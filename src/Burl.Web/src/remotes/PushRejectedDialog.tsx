import type { ReplacedCommits } from '../api/problem';
import { ChoiceDialog, type Choice } from '../ui/ChoiceDialog';
import { commitCount } from './commitCount';
import { CommitLines } from './CommitLines';
import type { RemoteOperations, RemoteQuestion } from './useRemoteOperations';

type PushRejectedQuestion = Extract<RemoteQuestion, { kind: 'push-rejected' }>;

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
  return (
    <>
      <p className="font-semibold">
        {replaced.isWholeBranch
          ? `A forced push deletes the whole history of the remote branch, ${commitCount(replaced.count)}:`
          : `A forced push deletes ${commitCount(replaced.count)} from the remote branch:`}
      </p>
      <CommitLines commits={replaced} label="Commits that a forced push deletes" />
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
