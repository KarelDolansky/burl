import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { fetchSettings, removeRecentRepository } from '../api/settings';
import { ErrorMessage } from '../ui/ErrorMessage';
import { settingsButtonClass, SettingsSection } from './fields';
import { useSettingsSearch } from './settingsSearch';

const title = 'Recent repositories';

/** The recently opened repositories of the start page, each with a way to forget it. */
export function RecentSettings() {
  const queryClient = useQueryClient();
  const settings = useQuery({ queryKey: queryKeys.settings, queryFn: fetchSettings });
  const remove = useMutation({
    mutationFn: removeRecentRepository,
    onSuccess: (updated) => {
      queryClient.setQueryData(queryKeys.settings, updated);
    },
  });
  const isFound = useSettingsSearch();
  const all = settings.data?.recentRepositories ?? [];
  const recent = all.filter(({ name, path }) => isFound(title, name, path));
  return (
    <SettingsSection title={title} words={recent.flatMap(({ name, path }) => [name, path])}>
      {settings.data !== undefined && all.length === 0 && (
        <p className="text-muted">No repositories opened yet.</p>
      )}
      {recent.length > 0 && (
        <ul aria-label={title} className="flex flex-col">
          {recent.map((repository) => (
            <li
              key={repository.path}
              className="flex items-center gap-2 border-t border-border py-1 first:border-t-0"
            >
              <span className="min-w-0 flex-1">
                <span className="block truncate">{repository.name}</span>
                <span className="block truncate text-small text-muted" title={repository.path}>
                  {repository.path}
                  {repository.exists ? '' : ' (missing)'}
                </span>
              </span>
              <button
                type="button"
                aria-label={`Remove ${repository.path} from the recent repositories`}
                className={settingsButtonClass}
                disabled={remove.isPending}
                onClick={() => {
                  remove.mutate(repository.path);
                }}
              >
                Remove
              </button>
            </li>
          ))}
        </ul>
      )}
      {remove.error !== null && <ErrorMessage error={remove.error} />}
    </SettingsSection>
  );
}
