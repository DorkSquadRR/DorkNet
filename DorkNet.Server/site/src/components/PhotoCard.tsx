import { Link } from 'react-router';
import { sizedPicture, type SitePhoto } from '../lib/types';
import { PlayerAvatar } from './PlayerAvatar';
import { plural, relativeTime } from '../lib/format';

// One photo in the feed. The link to the photo is stretched over the whole
// card (the after: box); links to people sit above it.
export function PhotoCard({ photo }: { photo: SitePhoto }) {
  const tagged = photo.taggedPlayers ?? [];
  return (
    <article className="card group relative overflow-hidden">
      <img
        src={sizedPicture(photo.imageUrl, 640)}
        alt={photo.caption || `Photo by ${photo.uploaderDisplayName}`}
        loading="lazy"
        onError={e => { e.currentTarget.style.display = 'none'; }}
        className="h-auto w-full bg-ink-850"
      />
      <div className="px-3 py-2.5">
        <div className="flex items-center gap-2">
          <PlayerAvatar id={photo.uploaderPlayerId} image={photo.uploaderProfileImageUrl} displayName={photo.uploaderDisplayName} size={26} />
          <span className="min-w-0 leading-[1.25]">
            <Link to={`/players/${photo.uploaderPlayerId}`} className="relative z-10 block truncate font-bold hover:underline">{photo.uploaderDisplayName}</Link>
            <Link
              to={`/photo/${photo.id}`}
              aria-label={`Photo by ${photo.uploaderDisplayName}, ${relativeTime(photo.createdAt)}`}
              className="block text-[12.5px] text-ink-400 after:absolute after:inset-0 after:rounded-lg focus-visible:outline-none focus-visible:after:outline focus-visible:after:outline-2 focus-visible:after:-outline-offset-2 focus-visible:after:outline-brand-300 group-hover:underline"
            >
              {relativeTime(photo.createdAt)}
            </Link>
          </span>
        </div>
        {photo.caption && <p className="mt-2 line-clamp-2">{photo.caption}</p>}
        {(photo.roomName || photo.cheerCount > 0) && (
          <p className="mt-1.5 text-[13px] text-ink-400">
            {[photo.roomName && `In ^${photo.roomName}`, photo.cheerCount > 0 && plural(photo.cheerCount, 'cheer')].filter(Boolean).join(', ')}
          </p>
        )}
        {tagged.length > 0 && (
          <p className="mt-0.5 text-[13px] text-ink-400">
            With {tagged.slice(0, 3).map((p, i) => (
              <span key={p.id}>{i > 0 && ', '}<Link to={`/players/${p.id}`} className="relative z-10 font-semibold text-ink-200 hover:underline">{p.displayName || p.username}</Link></span>
            ))}
            {tagged.length > 3 && ` and ${tagged.length - 3} more`}
          </p>
        )}
      </div>
    </article>
  );
}
