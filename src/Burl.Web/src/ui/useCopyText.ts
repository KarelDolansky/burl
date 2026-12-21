import { useMutation } from '@tanstack/react-query';

/** Copies text to the clipboard; keeps the last failure until it is dismissed. */
export function useCopyText() {
  const mutation = useMutation({ mutationFn: (text: string) => navigator.clipboard.writeText(text) });
  return {
    copy: (text: string) => {
      mutation.mutate(text);
    },
    failure: mutation.error,
    dismiss: mutation.reset,
  };
}
