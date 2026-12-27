import { useState } from 'react';
import { imageCdnUrl } from '../lib/types';

// A room's picture, or a plain box if it has none or it fails to load.
export function RoomPicture({ name, width, className }: { name: string | null | undefined; width: number; className: string }) {
  const [failed, setFailed] = useState<string | null>(null);
  const url = name && failed !== name ? imageCdnUrl(name, `width=${width}&sig=p1`) : null;
  return (
    <span className={`block shrink-0 overflow-hidden bg-ink-850 ${className}`}>
      {url && <img src={url} alt="" loading="lazy" className="size-full object-cover" onError={() => setFailed(name ?? null)} />}
    </span>
  );
}
