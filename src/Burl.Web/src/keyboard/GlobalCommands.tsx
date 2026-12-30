import { useQueryClient } from '@tanstack/react-query';
import { useMatch, useNavigate } from 'react-router';
import { gitSettingsPath } from '../gitSettings/gitSettingsPath';
import { startState } from '../shell/startRequest';
import { useCheckForUpdates } from '../shell/useUpdateCheck';
import { useCommand } from './useCommand';

/** Handlers of the commands that work everywhere in the window: navigation, refresh, open, settings and updates. */
export function GlobalCommands() {
  const navigate = useNavigate();
  const active = useMatch('/repo/:repoId/*')?.params.repoId ?? null;
  const isInSettings = useMatch('/settings') !== null;
  const queryClient = useQueryClient();
  const { check } = useCheckForUpdates();
  useCommand('navigation.back', () => {
    void navigate(-1);
  });
  useCommand('navigation.forward', () => {
    void navigate(1);
  });
  useCommand('view.refresh', () => {
    void queryClient.invalidateQueries();
  });
  useCommand('repository.open', () => {
    void navigate('/', { state: startState({ kind: 'pick-folder' }) });
  });
  useCommand('repository.clone', () => {
    void navigate('/', { state: startState({ kind: 'clone' }) });
  });
  useCommand('repository.create', () => {
    void navigate('/', { state: startState({ kind: 'create' }) });
  });
  useCommand('app.settings', () => {
    void navigate('/settings', { replace: isInSettings });
  });
  useCommand('app.gitSettings', () => {
    void navigate(gitSettingsPath(active));
  });
  useCommand('app.checkForUpdates', check);
  return null;
}
