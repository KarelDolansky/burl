import { ApiError } from '../api/problem';
import { IdentityAction } from '../gitSettings/IdentityAction';
import { RepairAction } from '../repair/RepairAction';

/**
 * Shows a failed call. git failures show the command and its stderr; dubious ownership shows the
 * `safe.directory` command for the user to run (Burl never runs it). Damage of the repository offers its repair, and a missing
 * name or e-mail the dialog that sets it.
 */
export function ErrorMessage({ error }: { error: Error }) {
  const problem = error instanceof ApiError ? error.problem : undefined;
  return (
    <div
      role="alert"
      className="flex flex-col gap-1 rounded-ui border border-del-strong bg-del-bg p-2 wrap-anywhere text-text"
    >
      <p className="font-semibold">{problem?.title ?? 'Something went wrong'}</p>
      {problem?.command === undefined ? (
        <p>{error.message}</p>
      ) : (
        <p>It ended with exit code {problem.exitCode}.</p>
      )}
      {problem?.command !== undefined && (
        <pre className="overflow-x-auto font-mono text-small whitespace-pre-wrap">
          {problem.command}
          {problem.standardError !== undefined && problem.standardError !== ''
            ? `\n${problem.standardError}`
            : ''}
        </pre>
      )}
      {problem?.paths !== undefined && problem.paths.length > 0 && (
        <pre className="max-h-48 overflow-auto font-mono text-small whitespace-pre-wrap">
          {problem.paths.join('\n')}
        </pre>
      )}
      {problem?.output !== undefined && problem.output !== '' && problem.output !== error.message && (
        <pre className="max-h-48 overflow-auto font-mono text-small whitespace-pre-wrap">
          {problem.output}
        </pre>
      )}
      {problem?.safeDirectoryCommand !== undefined && (
        <>
          <p>If you trust this repository, run:</p>
          <pre className="overflow-x-auto font-mono text-small select-all">
            {problem.safeDirectoryCommand}
          </pre>
        </>
      )}
      {error instanceof ApiError && <RepairAction error={error} />}
      {error instanceof ApiError && error.kind === 'identity-missing' && <IdentityAction />}
    </div>
  );
}
