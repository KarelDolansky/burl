import { useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import { startState } from '../shell/startRequest';
import { useCommand } from './useCommand';

/** Handlers of the commands that work everywhere in the window: navigation, refresh, open and settings. */
export function GlobalCommands() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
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
    void navigate('/settings');
  });
  return null;
}
