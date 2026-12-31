import { useState } from 'react';
import { sizedPicture } from '../lib/types';

// A room's picture, or a plain box if it has none or it fails to load.
export function RoomPicture({ image, width, className }: { image: string | null; width: number; className: string }) {
  const [failed, setFailed] = useState<string | null>(null);
  return (
    <span className={`block shrink-0 overflow-hidden bg-ink-850 ${className}`}>
      {image && failed !== image && (
        <img src={sizedPicture(image, width)} alt="" loading="lazy" className="size-full object-cover" onError={() => setFailed(image)} />
      )}
    </span>
  );
}
