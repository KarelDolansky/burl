import type { ComponentProps, ReactNode } from 'react';
import { CheckboxField, NumberField, SelectField, TextField, type SelectFieldProps } from './fields';

/** One setting of a section, with the texts that the search finds it by. */
export interface SettingItem {
  label: string;
  texts: readonly string[];
  field: ReactNode;
}

interface Words {
  /** Other words for the setting, only for the search. */
  words?: string;
}

function item(
  { label, hint = '', words = '' }: { label: string; hint?: string } & Words,
  field: ReactNode,
  options: readonly { label: string }[] = [],
): SettingItem {
  return { label, texts: [label, hint, words, ...options.map((option) => option.label)], field };
}

export function selectSetting<T extends string>({ words = '', ...props }: SelectFieldProps<T> & Words) {
  return item({ ...props, words }, <SelectField {...props} />, props.options);
}

export function checkboxSetting({ words = '', ...props }: ComponentProps<typeof CheckboxField> & Words) {
  return item({ ...props, words }, <CheckboxField {...props} />);
}

export function numberSetting({ words = '', ...props }: ComponentProps<typeof NumberField> & Words) {
  return item({ ...props, words }, <NumberField {...props} />);
}

export function textSetting({ words = '', ...props }: ComponentProps<typeof TextField> & Words) {
  return item({ ...props, words }, <TextField {...props} />);
}
