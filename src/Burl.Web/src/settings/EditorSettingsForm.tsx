import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState } from 'react';
import {
  fetchEditor,
  saveEditorSettings,
  testEditor,
  type EditorInfo,
  type EditorSettings,
} from '../api/editor';
import { queryKeys } from '../api/queryKeys';
import { fetchSettings } from '../api/settings';
import { ErrorMessage } from '../ui/ErrorMessage';
import { settingsButtonClass, SettingsSection } from './fields';

type Mode = 'automatic' | 'preset' | 'command';

interface Draft {
  mode: Mode;
  preset: string;
  command: string;
  terminalCommand: string;
}

const sources: Record<EditorInfo['source'], string> = {
  Setting: 'chosen here',
  Environment: 'from $VISUAL or $EDITOR',
  Detected: 'detected',
  SystemDefault: 'the system default application, without line positioning',
};

const inputClass =
  'h-7 w-full rounded-ui border border-border bg-bg px-2 outline-none focus-visible:border-focus';

function draftOf(settings: EditorSettings, presets: EditorInfo['presets']): Draft {
  const preset = settings.preset ?? '';
  const command = settings.command ?? '';
  return {
    mode: preset !== '' ? 'preset' : command !== '' ? 'command' : 'automatic',
    preset:
      preset !== '' ? preset : (presets.find((candidate) => candidate.installed)?.id ?? presets[0]?.id ?? ''),
    command,
    terminalCommand: settings.terminalCommand ?? '',
  };
}

function settingsOf(draft: Draft): EditorSettings {
  const terminalCommand = draft.terminalCommand.trim() === '' ? null : draft.terminalCommand;
  return {
    preset: draft.mode === 'preset' ? draft.preset : null,
    command: draft.mode === 'command' ? draft.command : null,
    terminalCommand,
  };
}

function sameSettings(a: EditorSettings, b: EditorSettings): boolean {
  return (
    (a.preset ?? null) === (b.preset ?? null) &&
    (a.command ?? null) === (b.command ?? null) &&
    (a.terminalCommand ?? null) === (b.terminalCommand ?? null)
  );
}

const title = 'External editor';
const terminalLabel = 'Terminal command for terminal editors';

const modes: readonly { value: Mode; label: string }[] = [
  { value: 'automatic', label: 'Automatic' },
  { value: 'preset', label: 'A known editor' },
  { value: 'command', label: 'A command' },
];

/**
 * External editor settings: automatic detection, a known editor or a command template, and the terminal
 * command for terminal editors. Shows the editor files open in and opens a sample file in it to test it.
 */
export function EditorSettingsForm() {
  const settings = useQuery({ queryKey: queryKeys.settings, queryFn: fetchSettings });
  const editor = useQuery({ queryKey: queryKeys.editor, queryFn: fetchEditor });
  if (settings.data === undefined || editor.data === undefined) {
    const failure = settings.error ?? editor.error;
    return (
      <SettingsSection title={title}>
        {failure !== null ? <ErrorMessage error={failure} /> : <p className="text-muted">Loading…</p>}
      </SettingsSection>
    );
  }
  return <EditorForm saved={settings.data.editor} editor={editor.data} />;
}

function EditorForm({ saved, editor }: { saved: EditorSettings; editor: EditorInfo }) {
  const id = useId();
  const queryClient = useQueryClient();
  const [draft, setDraft] = useState(() => draftOf(saved, editor.presets));
  const changed = !sameSettings(settingsOf(draft), saved);
  const save = useMutation({
    mutationFn: () => saveEditorSettings(settingsOf(draft)),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.settings }),
        queryClient.invalidateQueries({ queryKey: queryKeys.editor }),
      ]);
    },
  });
  const test = useMutation({ mutationFn: testEditor });
  const change = (next: Partial<Draft>) => {
    setDraft({ ...draft, ...next });
    save.reset();
    test.reset();
  };

  return (
    <SettingsSection
      title={title}
      words={[
        editor.name,
        terminalLabel,
        'open files with',
        ...modes.map(({ label }) => label),
        ...editor.presets.map(({ name }) => name),
      ]}
    >
      <p>
        Files open in <span className="font-semibold">{editor.name}</span> ({sources[editor.source]}).
      </p>
      {editor.problem !== null && <p className="text-del-strong">{editor.problem}</p>}
      <fieldset className="flex flex-col gap-2">
        <legend className="sr-only">Editor</legend>
        {modes.map((mode) => (
          <label key={mode.value} className="flex items-center gap-2">
            <input
              type="radio"
              name={`${id}-mode`}
              className="accent-accent"
              checked={draft.mode === mode.value}
              onChange={() => {
                change({ mode: mode.value });
              }}
            />
            {mode.label}
          </label>
        ))}
      </fieldset>
      {draft.mode === 'preset' && (
        <select
          aria-label="Known editor"
          className="h-7 rounded-ui border border-border bg-bg px-2"
          value={draft.preset}
          onChange={(event) => {
            change({ preset: event.target.value });
          }}
        >
          {editor.presets.map((preset) => (
            <option key={preset.id} value={preset.id}>
              {preset.name}
              {preset.isTerminal ? ' (terminal)' : ''}
              {preset.installed ? '' : ' (not found)'}
            </option>
          ))}
        </select>
      )}
      {draft.mode === 'command' && (
        <div className="flex flex-col gap-1">
          <label htmlFor={`${id}-command`}>Command</label>
          <input
            id={`${id}-command`}
            spellCheck={false}
            className={inputClass}
            placeholder="my-editor --line {line} {file}"
            value={draft.command}
            onChange={(event) => {
              change({ command: event.target.value });
            }}
          />
          <span className="text-small text-muted">
            Run directly, not through a shell. {'{file}'} is the file, {'{line}'} the line.
          </span>
        </div>
      )}
      <div className="flex flex-col gap-1">
        <label htmlFor={`${id}-terminal`}>{terminalLabel}</label>
        <input
          id={`${id}-terminal`}
          spellCheck={false}
          className={inputClass}
          placeholder={editor.terminal.name}
          value={draft.terminalCommand}
          onChange={(event) => {
            change({ terminalCommand: event.target.value });
          }}
        />
        <span className="text-small text-muted">
          With a {'{command}'} word, for example <code className="font-mono">kitty -e {'{command}'}</code>.
          Empty uses {editor.terminal.name}.
        </span>
      </div>
      <div className="flex items-center gap-2">
        <button
          type="button"
          className={settingsButtonClass}
          disabled={!changed || save.isPending}
          onClick={() => {
            save.mutate();
          }}
        >
          Save
        </button>
        <button
          type="button"
          className={settingsButtonClass}
          disabled={changed || test.isPending}
          title={changed ? 'Save the settings first.' : 'Open a sample file at line 3'}
          onClick={() => {
            test.mutate();
          }}
        >
          Test
        </button>
        {test.isSuccess && <span className="text-small text-muted">Opened a sample file.</span>}
      </div>
      {save.error !== null && <ErrorMessage error={save.error} />}
      {test.error !== null && <ErrorMessage error={test.error} />}
    </SettingsSection>
  );
}
