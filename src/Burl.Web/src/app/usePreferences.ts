import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { fetchSettings, savePreferences, type Preferences, type Settings } from '../api/settings';

/**
 * The user's preferences and a setter that applies a change at once (optimistically) and saves it. `undefined`
 * until the settings have loaded.
 */
export function usePreferences(): {
  preferences: Preferences | undefined;
  update: (change: Partial<Preferences>) => void;
} {
  const queryClient = useQueryClient();
  const settings = useQuery({ queryKey: queryKeys.settings, queryFn: fetchSettings });
  const save = useMutation({
    mutationFn: savePreferences,
    onMutate: async (preferences) => {
      await queryClient.cancelQueries({ queryKey: queryKeys.settings });
      const previous = queryClient.getQueryData<Settings>(queryKeys.settings);
      if (previous !== undefined) {
        queryClient.setQueryData<Settings>(queryKeys.settings, { ...previous, preferences });
      }
      return { previous };
    },
    onError: (_error, _preferences, context) => {
      if (context?.previous !== undefined) {
        queryClient.setQueryData(queryKeys.settings, context.previous);
      }
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: queryKeys.settings }),
  });

  const preferences = settings.data?.preferences;
  return {
    preferences,
    update: (change) => {
      const current = queryClient.getQueryData<Settings>(queryKeys.settings)?.preferences;
      if (current !== undefined) {
        save.mutate({ ...current, ...change });
      }
    },
  };
}
