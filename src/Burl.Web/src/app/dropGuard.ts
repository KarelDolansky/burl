/**
 * Refuses files and links dropped on the window: the web view would open them in place of Burl. Dragged text can
 * still be dropped into a field. Returns a function that ends it.
 */
export function guardDrops(target: Window): () => void {
  const refuse = (event: DragEvent) => {
    const transfer = event.dataTransfer;
    if (transfer !== null && (transfer.types.includes('Files') || transfer.types.includes('text/uri-list'))) {
      event.preventDefault();
      transfer.dropEffect = 'none';
    }
  };
  target.addEventListener('dragover', refuse);
  target.addEventListener('drop', refuse);
  return () => {
    target.removeEventListener('dragover', refuse);
    target.removeEventListener('drop', refuse);
  };
}
