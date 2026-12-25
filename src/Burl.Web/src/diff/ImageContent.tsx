import { useState } from 'react';
import type { FileContent } from '../api/repositories';

/** The picture of an image file, or that it cannot be shown because the file is damaged. */
export function ImageContent({ content, alt }: { content: FileContent; alt: string }) {
  const source = `data:${content.mediaType ?? 'image/png'};base64,${content.imageBase64 ?? ''}`;
  const [broken, setBroken] = useState<string | null>(null);
  if (broken === source) {
    return <p className="text-muted">The image is damaged and cannot be shown.</p>;
  }
  return (
    <img
      src={source}
      alt={alt}
      className="max-h-full max-w-full border border-border bg-chequer object-contain"
      onError={() => {
        setBroken(source);
      }}
    />
  );
}
