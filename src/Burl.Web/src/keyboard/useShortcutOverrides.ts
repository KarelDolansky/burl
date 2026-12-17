import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { fetchSettings, saveKeyboardShortcuts, type Settings } from '../api/settings';
import { noOverrides, type ShortcutOverrides } from './keymap';

const saveKey = ['save-keyboard-shortcuts'] as const;

function toRecord(overrides: ShortcutOverrides): Record<string, string[]> {
  return Object.fromEntries(Object.entries(overrides).map(([id, keys]) => [id, [...keys]]));
}

/**
 * The user's changes to the default shortcuts (none until the settings have loaded) and a setter that applies new
 * ones at once and saves them. Saves run one after another; the settings are read again after the last one, which
 * also undoes a failed save.
 */
export function useShortcutOverrides(): {
  overrides: ShortcutOverrides;
  loaded: boolean;
  save: (overrides: ShortcutOverrides) => void;
  error: Error | null;
} {
  const queryClient = useQueryClient();
  const settings = useQuery({ queryKey: queryKeys.settings, queryFn: fetchSettings });
  const mutation = useMutation({
    mutationKey: saveKey,
    scope: { id: 'keyboard-shortcuts' },
    mutationFn: (overrides: ShortcutOverrides) => saveKeyboardShortcuts(toRecord(overrides)),
    onSettled: () =>
      queryClient.isMutating({ mutationKey: saveKey }) === 1
        ? queryClient.invalidateQueries({ queryKey: queryKeys.settings })
        : undefined,
  });

  return {
    overrides: settings.data?.keyboardShortcuts.overrides ?? noOverrides,
    loaded: settings.data !== undefined,
    save: (overrides) => {
      const current = queryClient.getQueryData<Settings>(queryKeys.settings);
      if (current === undefined) {
        return;
      }
      void queryClient.cancelQueries({ queryKey: queryKeys.settings });
      queryClient.setQueryData<Settings>(queryKeys.settings, {
        ...current,
        keyboardShortcuts: { overrides: toRecord(overrides) },
      });
      mutation.mutate(overrides);
    },
    error: mutation.error,
  };
}
