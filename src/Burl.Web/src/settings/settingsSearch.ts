import { createContext, useContext } from 'react';
import { searcher, type Searcher } from '../ui/searcher';

/** What the search of the settings page finds; without one, everything. */
export const SettingsSearchContext = createContext<Searcher>(searcher(''));

export function useSettingsSearch(): Searcher {
  return useContext(SettingsSearchContext);
}
