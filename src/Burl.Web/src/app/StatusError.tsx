import { useContext } from 'react';
import { ApiError } from '../api/problem';
import { KeyboardContext } from '../keyboard/keyboardContext';
import { ErrorMessage } from '../ui/ErrorMessage';

const buttonClass = 'rounded-ui border border-border px-2 text-small hover:bg-hover';

/** Why the changes or the files of HEAD cannot be shown. When git cannot read the last commit, it leads to the earlier ones. */
export function StatusError({ error }: { error: Error }) {
  const { run } = useContext(KeyboardContext);
  if (!(error instanceof ApiError) || error.kind !== 'head-unreadable') {
    return <ErrorMessage error={error} />;
  }
  return (
    <div className="flex flex-col gap-2">
      <ErrorMessage error={error} />
      <div className="flex flex-wrap items-center gap-2">
        <span>Find an earlier commit in:</span>
        <button
          type="button"
          className={buttonClass}
          onClick={() => {
            run('branch.recover');
          }}
        >
          Lost commits…
        </button>
        <button
          type="button"
          className={buttonClass}
          onClick={() => {
            run('view.history');
          }}
        >
          History
        </button>
      </div>
    </div>
  );
}
