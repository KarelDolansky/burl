import { useNavigate } from 'react-router';
import { ApiError } from '../api/problem';
import { ErrorMessage } from '../ui/ErrorMessage';

/**
 * Why data from github.com is missing: no remote there, no sign-in (with the way to Settings), the rate limit until
 * its reset, or any other failure.
 */
export function GitHubNotice({ error }: { error: Error }) {
  const navigate = useNavigate();
  const kind = error instanceof ApiError ? error.kind : undefined;
  if (kind === 'no-github-repository') {
    return <p className="p-pad text-muted">No remote of this repository points to github.com.</p>;
  }
  if (kind === 'github-not-signed-in') {
    return (
      <div className="flex flex-col items-start gap-2 p-pad">
        <p className="text-muted">Sign in to GitHub to see this.</p>
        <button
          type="button"
          className="rounded-ui border border-border px-2 hover:bg-hover"
          onClick={() => {
            void navigate('/settings');
          }}
        >
          Open the settings
        </button>
      </div>
    );
  }
  if (kind === 'github-rate-limited') {
    const until = error instanceof ApiError ? error.problem?.until : undefined;
    const time = until === undefined ? null : new Date(until).toLocaleTimeString();
    return (
      <p className="p-pad text-muted">
        GitHub's rate limit is reached{time === null ? '' : ` until ${time}`}. Burl asks again after that.
      </p>
    );
  }
  return (
    <div className="p-pad">
      <ErrorMessage error={error} />
    </div>
  );
}
