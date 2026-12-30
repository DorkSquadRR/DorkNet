import { useState } from 'react';
import { sizedPicture } from '../lib/types';

// Dark enough for white initials; one per person, picked by account number.
// The admin panel uses the same ones, so a player looks the same on both.
const COLOURS = ['#a63d57', '#1f6f8b', '#7a5a1e', '#2f6b3f', '#5a3fd0', '#8b4a1f', '#a02f7a', '#44506b', '#1d7a6b', '#6b4a8b'];

// Round profile picture, or the first letter of the name if there is none
// or it fails to load.
export function PlayerAvatar({ id, image, displayName, size = 34, className = '' }: {
  id: number;
  image?: string | null;
  displayName: string;
  size?: number;
  className?: string;
}) {
  const [failed, setFailed] = useState<string | null>(null);
  const dim = { width: size, height: size };
  if (!image || failed === image) {
    return (
      <span
        aria-hidden="true"
        style={{ ...dim, fontSize: size * 0.42, background: COLOURS[Math.abs(id) % COLOURS.length] }}
        className={`flex shrink-0 items-center justify-center rounded-full font-bold leading-none text-white ${className}`}
      >
        {Array.from(displayName || '?')[0].toUpperCase()}
      </span>
    );
  }
  return (
    <img
      src={sizedPicture(image, Math.max(size * 2, 64), true)}
      style={dim}
      onError={() => setFailed(image)}
      alt=""
      className={`shrink-0 rounded-full bg-ink-800 object-cover ${className}`}
      loading="lazy"
    />
  );
}
