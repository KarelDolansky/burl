import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { fetchSettings, savePreferences, type Preferences, type Settings } from '../api/settings';

const saveKey = ['save-preferences'] as const;

/**
 * The user's preferences and a setter that applies a change at once (optimistically) and saves it. `undefined`
 * until the settings have loaded. Saves run one after another, each with all preferences, so the last change wins
 * however long the server takes; the settings are read again after the last save, which also undoes a failed one.
 */
export function usePreferences(): {
  preferences: Preferences | undefined;
  update: (change: Partial<Preferences>) => void;
} {
  const queryClient = useQueryClient();
  const settings = useQuery({ queryKey: queryKeys.settings, queryFn: fetchSettings });
  const save = useMutation({
    mutationKey: saveKey,
    scope: { id: 'preferences' },
    mutationFn: savePreferences,
    onSettled: () =>
      queryClient.isMutating({ mutationKey: saveKey }) === 1
        ? queryClient.invalidateQueries({ queryKey: queryKeys.settings })
        : undefined,
  });

  const preferences = settings.data?.preferences;
  return {
    preferences,
    update: (change) => {
      const current = queryClient.getQueryData<Settings>(queryKeys.settings);
      if (current === undefined) {
        return;
      }
      const next = { ...current.preferences, ...change };
      // A read still in flight would overwrite the change with what the server had before it.
      void queryClient.cancelQueries({ queryKey: queryKeys.settings });
      queryClient.setQueryData<Settings>(queryKeys.settings, { ...current, preferences: next });
      save.mutate(next);
    },
  };
}
