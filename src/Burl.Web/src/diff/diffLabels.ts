import type { IntralineHighlight, WhitespaceMode } from '../api/settings';

export const highlightLabels: Record<IntralineHighlight, string> = {
  Words: 'Highlight words',
  Characters: 'Highlight characters',
  Lines: 'Highlight lines',
  None: 'No highlighting',
};

export const whitespaceLabels: Record<WhitespaceMode, string> = {
  None: 'Do not ignore whitespace',
  IgnoreAtLineEnd: 'Ignore trailing whitespace',
  IgnoreAll: 'Ignore all whitespace',
  IgnoreAllAndBlankLines: 'Ignore whitespace and blank lines',
};
