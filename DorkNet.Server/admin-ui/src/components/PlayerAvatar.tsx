import { useState } from 'react';
import { Link } from 'react-router';
import { profileImageUrl } from '../lib/types';

// Dark enough for white initials; one per person, picked by account number.
const COLOURS = ['#a63d57', '#1f6f8b', '#7a5a1e', '#2f6b3f', '#5a3fd0', '#8b4a1f', '#a02f7a', '#44506b', '#1d7a6b', '#6b4a8b'];

// Round profile picture, or the first letter of the name if there is none
// or it fails to load. The CDN resizes to the width we ask for.
export function PlayerAvatar({ id, name, displayName, size = 30, className = '' }: {
  id?: number;
  name?: string | null;
  displayName?: string | null;
  size?: number;
  className?: string;
}) {
  const [failed, setFailed] = useState<string | null>(null);
  const url = name && failed !== name ? profileImageUrl(name, Math.max(size * 2, 64)) : null;
  const dim = { width: size, height: size };
  if (!url) {
    return (
      <span
        aria-hidden="true"
        style={{ ...dim, fontSize: size * 0.42, background: COLOURS[Math.abs(id ?? 7) % COLOURS.length] }}
        className={`flex shrink-0 items-center justify-center rounded-full font-bold leading-none text-white ${className}`}
      >
        {Array.from(displayName || '?')[0].toUpperCase()}
      </span>
    );
  }
  return (
    <img
      src={url}
      style={dim}
      onError={() => setFailed(name ?? null)}
      alt=""
      className={`shrink-0 rounded-full bg-ink-800 object-cover ${className}`}
      loading="lazy"
    />
  );
}

// A player in a table: picture, name and, when it differs, the username.
export function PlayerCell({ id, username, name, image, note, size = 30 }: {
  id: number;
  username: string;
  name: string;
  image?: string | null;
  note?: React.ReactNode;
  size?: number;
}) {
  const handle = name.toLowerCase() === username.toLowerCase() ? null : `@${username}`;
  return (
    <span className="flex items-center gap-2.5">
      <PlayerAvatar id={id} name={image} displayName={name} size={size} />
      <span className="min-w-0 leading-[1.25]">
        <Link to={`/players/${id}`} className="block font-bold hover:underline">{name}</Link>
        {(handle || note) && <small className="block text-[12.5px] text-ink-400">{handle}{handle && note ? ', ' : ''}{note}</small>}
      </span>
    </span>
  );
}
