import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { FileContent } from '../api/repositories';
import { json, mockApi } from '../test/mockApi';
import { EncodingNote, EncodingPicker } from './EncodingPicker';

function text(encoding: string, extra: Partial<FileContent> = {}): FileContent {
  return {
    kind: 'Text',
    size: 5,
    text: 'hello',
    encoding,
    hasByteOrderMark: false,
    isLossy: false,
    encodingSource: 'Utf8',
    ...extra,
  };
}

function renderPicker(props: Partial<Parameters<typeof EncodingPicker>[0]> = {}) {
  const onPick = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient()}>
      <EncodingPicker old={null} current={text('utf-8')} picked={null} onPick={onPick} {...props} />
    </QueryClientProvider>,
  );
  return onPick;
}

function optionValues(select: HTMLElement): string[] {
  return [...select.querySelectorAll('option')].map((option) => option.value);
}

describe('EncodingPicker', () => {
  beforeEach(() => {
    mockApi({
      'GET /api/encodings': () =>
        json([
          { name: 'utf-8', displayName: 'Unicode (UTF-8)', isFallback: false },
          { name: 'windows-1250', displayName: 'Central European (Windows)', isFallback: false },
          { name: 'windows-1252', displayName: 'Western European (Windows)', isFallback: true },
        ]),
    });
  });

  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows the detected encoding and how it was chosen', async () => {
    renderPicker({ current: text('windows-1252', { encodingSource: 'Fallback' }) });

    const select = screen.getByRole<HTMLSelectElement>('combobox', { name: 'Encoding' });
    expect(select.value).toBe('windows-1252');
    expect(select.title).toBe('Encoding: windows-1252, not valid UTF-8, decoded with the fallback encoding');
    expect(await screen.findByRole('option', { name: 'windows-1250' })).toBeDefined();
    expect(optionValues(select)).toEqual(['utf-8', 'windows-1250', 'windows-1252']);
  });

  it('offers an encoding outside the list when the file uses it', async () => {
    renderPicker({ current: text('ibm437', { encodingSource: 'WorkingTreeEncodingAttribute' }) });

    await screen.findByRole('option', { name: 'windows-1250' });
    expect(optionValues(screen.getByRole('combobox', { name: 'Encoding' }))).toEqual([
      'ibm437',
      'utf-8',
      'windows-1250',
      'windows-1252',
    ]);
  });

  it('uses the old side when the file was deleted', () => {
    renderPicker({ old: text('windows-1250'), current: null });

    expect(screen.getByRole<HTMLSelectElement>('combobox', { name: 'Encoding' }).value).toBe('windows-1250');
  });

  it('shows nothing for content that is not text', () => {
    renderPicker({ current: { kind: 'Binary', size: 10, hasByteOrderMark: false, isLossy: false } });

    expect(screen.queryByRole('combobox', { name: 'Encoding' })).toBeNull();
  });

  it('picks an encoding and goes back to detection', async () => {
    const onPick = renderPicker();
    fireEvent.change(screen.getByRole('combobox', { name: 'Encoding' }), {
      target: {
        value: (await screen.findByRole<HTMLOptionElement>('option', { name: 'windows-1250' })).value,
      },
    });
    expect(onPick).toHaveBeenLastCalledWith('windows-1250');

    cleanup();
    const again = renderPicker({
      current: text('windows-1250', { encodingSource: 'RequestedByUser' }),
      picked: 'windows-1250',
    });
    const select = screen.getByRole<HTMLSelectElement>('combobox', { name: 'Encoding' });
    expect(select.title).toBe('Encoding: windows-1250, picked for this file');
    fireEvent.change(select, { target: { value: '' } });
    expect(again).toHaveBeenLastCalledWith(null);
  });
});

describe('EncodingNote', () => {
  afterEach(cleanup);

  it('marks a byte order mark and a different encoding of the old side', () => {
    render(
      <EncodingNote
        old={text('windows-1250', { encodingSource: 'Fallback' })}
        current={text('utf-8', { hasByteOrderMark: true, encodingSource: 'ByteOrderMark' })}
      />,
    );

    expect(screen.getByText('windows-1250 → utf-8 BOM').title).toBe(
      'Encoding: utf-8, detected from the byte order mark, with byte order mark. Old side: windows-1250',
    );
  });

  it('names an encoding that was guessed', () => {
    render(<EncodingNote old={null} current={text('windows-1252', { encodingSource: 'Fallback' })} />);

    expect(screen.getByText('windows-1252').title).toContain('not valid UTF-8');
  });

  it('shows nothing for plain UTF-8', () => {
    const { container } = render(<EncodingNote old={text('utf-8')} current={text('utf-8')} />);

    expect(container.childElementCount).toBe(0);
  });
});
