import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { KeyboardProvider } from '../keyboard/KeyboardProvider';
import { noOverrides } from '../keyboard/keymap';
import { useCommand } from '../keyboard/useCommand';
import { CommandPalette } from './CommandPalette';

function Handler({ id, run }: { id: string; run: () => void }) {
  useCommand(id, run);
  return null;
}

function renderPalette(handlers: Record<string, () => void>) {
  render(
    <KeyboardProvider overrides={{ ...noOverrides, 'view.refresh': ['F5', 'Ctrl+R'] }}>
      {Object.entries(handlers).map(([id, run]) => (
        <Handler key={id} id={id} run={run} />
      ))}
      <CommandPalette />
    </KeyboardProvider>,
  );
  fireEvent.keyDown(window, { key: 'k', code: 'KeyK', ctrlKey: true });
  return screen.getByRole('dialog', { name: 'Commands' });
}

function optionTexts(dialog: HTMLElement): string[] {
  return within(dialog)
    .queryAllByRole('option')
    .map((option) => option.textContent);
}

describe('CommandPalette', () => {
  afterEach(() => {
    cleanup();
  });

  it('lists the commands that can run here with their shortcuts', () => {
    const dialog = renderPalette({ 'view.refresh': vi.fn(), 'app.settings': vi.fn() });

    expect(optionTexts(dialog)).toEqual(['Views:RefreshF5Ctrl+R', 'Application:SettingsCtrl+,']);
  });

  it('narrows the list as a command is typed and runs the chosen one', () => {
    const refresh = vi.fn();
    const settings = vi.fn();
    const dialog = renderPalette({ 'view.refresh': refresh, 'app.settings': settings });
    const input = within(dialog).getByRole('combobox', { name: 'Command' });

    fireEvent.change(input, { target: { value: 'sett' } });
    expect(optionTexts(dialog)).toEqual(['Application:SettingsCtrl+,']);
    fireEvent.keyDown(input, { key: 'Enter' });

    expect(screen.queryByRole('dialog')).toBeNull();
    expect(settings).toHaveBeenCalledTimes(1);
    expect(refresh).not.toHaveBeenCalled();
  });

  it('moves with the arrow keys, runs a clicked command and closes with Escape', () => {
    const refresh = vi.fn();
    const settings = vi.fn();
    let dialog = renderPalette({ 'view.refresh': refresh, 'app.settings': settings });
    const input = within(dialog).getByRole('combobox');

    fireEvent.keyDown(input, { key: 'ArrowDown' });
    expect(within(dialog).getByRole('option', { selected: true }).textContent).toContain('Settings');
    fireEvent.keyDown(input, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();

    fireEvent.keyDown(window, { key: 'k', code: 'KeyK', ctrlKey: true });
    dialog = screen.getByRole('dialog', { name: 'Commands' });
    fireEvent.click(within(dialog).getByRole('option', { name: /Refresh/ }));

    expect(refresh).toHaveBeenCalledTimes(1);
    expect(settings).not.toHaveBeenCalled();
  });

  it('says when no command matches', () => {
    const dialog = renderPalette({ 'view.refresh': vi.fn() });

    fireEvent.change(within(dialog).getByRole('combobox'), { target: { value: 'zzz' } });

    expect(within(dialog).getByText('No command matches.')).toBeTruthy();
  });
});
