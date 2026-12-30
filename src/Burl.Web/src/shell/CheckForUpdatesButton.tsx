import { useCheckForUpdates } from './useUpdateCheck';

export function CheckForUpdatesButton({ className }: { className: string }) {
  const { check, isChecking } = useCheckForUpdates();
  return (
    <button type="button" className={className} disabled={isChecking} onClick={check}>
      {isChecking ? 'Checking…' : 'Check for updates'}
    </button>
  );
}
