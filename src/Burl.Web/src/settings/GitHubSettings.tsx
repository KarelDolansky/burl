import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  cancelGitHubSignIn,
  fetchGitHubAccount,
  fetchGitHubSignIn,
  openWebPage,
  signOutOfGitHub,
  startGitHubSignIn,
  turnOnGitHubCliSignIn,
  type GitHubAccountStatus,
  type GitHubSignInProgress,
} from '../api/github';
import { queryKeys } from '../api/queryKeys';
import { ErrorMessage } from '../ui/ErrorMessage';
import { useCopyText } from '../ui/useCopyText';
import { settingsButtonClass, SettingsSection } from './fields';

/** How often the UI asks whether the code was entered; the backend polls github.com at the pace GitHub sets. */
const signInRefreshMs = 2000;

/** The github.com account Burl reads pull requests and checks with: its own sign-in, else the GitHub CLI's. */
export function GitHubSettings() {
  const queryClient = useQueryClient();
  const account = useQuery({ queryKey: queryKeys.gitHubAccount, queryFn: fetchGitHubAccount });
  const refreshAccount = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: queryKeys.gitHubAccount }),
      // Another account may see other repositories, and nobody signed in sees none.
      queryClient.resetQueries({ queryKey: queryKeys.allGitHubData }),
    ]);
  };
  const signOut = useMutation({ mutationFn: signOutOfGitHub, onSettled: refreshAccount });
  const cliSignIn = useMutation({ mutationFn: turnOnGitHubCliSignIn, onSettled: refreshAccount });
  const start = useMutation({
    mutationFn: startGitHubSignIn,
    onSuccess: (progress) => {
      queryClient.setQueryData(queryKeys.gitHubSignIn, progress);
    },
  });
  const signIn = useQuery({
    queryKey: queryKeys.gitHubSignIn,
    queryFn: async () => {
      const progress = await fetchGitHubSignIn();
      if (progress.state === 'SignedIn') {
        await refreshAccount();
      }
      return progress;
    },
    enabled: start.isSuccess,
    refetchInterval: (query) => (query.state.data?.state === 'Waiting' ? signInRefreshMs : false),
  });
  const cancel = useMutation({
    mutationFn: cancelGitHubSignIn,
    onSettled: () => {
      start.reset();
    },
  });

  const status = account.data;
  const failure = account.error ?? signOut.error ?? cliSignIn.error ?? start.error ?? cancel.error;
  return (
    <SettingsSection
      title="GitHub"
      words={['sign in out account login', 'pull requests checks', 'GitHub CLI gh', status?.login ?? '']}
    >
      {account.isPending && <p className="text-muted">Checking the sign-in…</p>}
      {status !== undefined && !status.enabled && (
        <p className="text-muted">GitHub access is turned off in the configuration.</p>
      )}
      {status?.enabled === true && status.login !== null && (
        <SignedIn
          status={status}
          busy={signOut.isPending}
          onSignOut={() => {
            signOut.mutate();
          }}
        />
      )}
      {status?.enabled === true && status.login === null && (
        <>
          {start.isSuccess && signIn.data !== undefined && signIn.data.state !== 'SignedIn' ? (
            <SignInCode
              progress={signIn.data}
              busy={cancel.isPending}
              onCancel={() => {
                cancel.mutate();
              }}
            />
          ) : (
            <SignedOut
              status={status}
              busy={start.isPending || cliSignIn.isPending || account.isFetching}
              onSignIn={() => {
                start.mutate();
              }}
              onUseCli={() => {
                cliSignIn.mutate();
              }}
              onRefresh={() => {
                void refreshAccount();
              }}
            />
          )}
        </>
      )}
      {failure !== null && <ErrorMessage error={failure} />}
    </SettingsSection>
  );
}

function SignedIn({
  status,
  busy,
  onSignOut,
}: {
  status: GitHubAccountStatus;
  busy: boolean;
  onSignOut: () => void;
}) {
  return (
    <div className="flex flex-col gap-1">
      <div className="flex items-center gap-2">
        <p className="flex-1">
          Signed in as <span className="font-semibold">{status.login}</span>
          {status.source === 'Cli' ? ' through the GitHub CLI' : ''}
        </p>
        <button type="button" className={settingsButtonClass} disabled={busy} onClick={onSignOut}>
          Sign out
        </button>
      </div>
      {status.source === 'Cli' && (
        <p className="text-small text-muted">
          Signing out stops Burl from using it; the GitHub CLI stays signed in.
        </p>
      )}
      {status.source === 'Burl' && !status.remembersSignIn && (
        <p className="text-small text-muted">
          The sign-in lasts until Burl closes
          {status.storeProblem === null ? ': no credential store is available.' : `: ${status.storeProblem}`}
        </p>
      )}
    </div>
  );
}

function SignedOut({
  status,
  busy,
  onSignIn,
  onUseCli,
  onRefresh,
}: {
  status: GitHubAccountStatus;
  busy: boolean;
  onSignIn: () => void;
  onUseCli: () => void;
  onRefresh: () => void;
}) {
  return (
    <div className="flex flex-col gap-2">
      <p className="text-muted">
        Not signed in. Pull requests and checks of repositories on GitHub need a sign-in.
      </p>
      <div className="flex flex-wrap items-center gap-2">
        {status.canSignIn && (
          <button type="button" className={settingsButtonClass} disabled={busy} onClick={onSignIn}>
            Sign in to GitHub
          </button>
        )}
        {status.cliInstalled && !status.usesCliSignIn && (
          <button type="button" className={settingsButtonClass} disabled={busy} onClick={onUseCli}>
            Use the GitHub CLI sign-in
          </button>
        )}
        {status.cliInstalled && status.usesCliSignIn && (
          <button type="button" className={settingsButtonClass} disabled={busy} onClick={onRefresh}>
            Check again
          </button>
        )}
      </div>
      {!status.canSignIn && (
        <p className="text-small text-muted">
          {status.cliInstalled
            ? 'Sign in with the GitHub CLI (gh auth login), then check again.'
            : 'Install the GitHub CLI and sign in with gh auth login.'}
        </p>
      )}
    </div>
  );
}

function SignInCode({
  progress,
  busy,
  onCancel,
}: {
  progress: GitHubSignInProgress;
  busy: boolean;
  onCancel: () => void;
}) {
  const copyText = useCopyText();
  const open = useMutation({ mutationFn: openWebPage });
  if (progress.state !== 'Waiting') {
    return (
      <div className="flex items-center gap-2">
        <p className="flex-1">{progress.problem ?? 'The sign-in ended.'}</p>
        <button type="button" className={settingsButtonClass} onClick={onCancel}>
          Back
        </button>
      </div>
    );
  }
  return (
    <div className="flex flex-col gap-2">
      <p>
        Enter this code on <span className="font-semibold">{progress.verificationUri}</span>:
      </p>
      <p aria-label="Sign-in code" className="font-mono text-lg font-semibold tracking-widest">
        {progress.userCode}
      </p>
      <div className="flex flex-wrap items-center gap-2">
        <button
          type="button"
          className={settingsButtonClass}
          onClick={() => {
            copyText.copy(progress.userCode);
          }}
        >
          Copy the code
        </button>
        <button
          type="button"
          className={settingsButtonClass}
          disabled={open.isPending}
          onClick={() => {
            open.mutate(progress.verificationUri);
          }}
        >
          Open GitHub
        </button>
        <button type="button" className={settingsButtonClass} disabled={busy} onClick={onCancel}>
          Cancel
        </button>
      </div>
      <p className="text-small text-muted">Waiting for the code to be entered…</p>
      {copyText.failure !== null && <ErrorMessage error={copyText.failure} />}
      {open.error !== null && <ErrorMessage error={open.error} />}
    </div>
  );
}
