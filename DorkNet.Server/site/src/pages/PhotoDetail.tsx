import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router';
import { get } from '../lib/api';
import type { SitePhoto } from '../lib/types';
import { PlayerAvatar } from '../components/PlayerAvatar';
import { Loading } from '../components/Panel';
import { absoluteTime, num, relativeTime } from '../lib/format';

export function PhotoDetail() {
  const { id } = useParams<{ id: string }>();
  const [photo, setPhoto] = useState<SitePhoto | null>(null);
  const [err, setErr] = useState<string | null>(null);

  useEffect(() => {
    if (!id) return;
    setErr(null);
    setPhoto(null);
    get<SitePhoto>(`/photos/${id}`).then(setPhoto).catch(e => setErr((e as Error).message));
  }, [id]);

  if (err) return (
    <div className="card max-w-lg p-5">
      <h1>Photo not found</h1>
      <p className="mb-4 mt-1 text-ink-400">{err}</p>
      <Link to="/feed" className="btn-secondary">All photos</Link>
    </div>
  );

  if (!photo) return <Loading what="the photo" />;

  return (
    <div>
      <Link to="/feed" className="link mb-3 inline-block">All photos</Link>

      <div className="card overflow-hidden grid grid-cols-1 lg:grid-cols-[1fr,360px]">
        <div className="flex items-center justify-center bg-ink-850">
          <img
            src={photo.imageUrl}
            alt={photo.caption || `Photo #${photo.id}`}
            className="w-full h-auto max-h-[80vh] object-contain"
          />
        </div>
        <aside className="flex flex-col gap-4 px-4 py-4 sm:px-[18px]">
          <div>
            <Link
              to={`/players/${photo.uploaderPlayerId}`}
              className="flex items-center gap-3 group"
            >
              <PlayerAvatar
                id={photo.uploaderPlayerId}
                image={photo.uploaderProfileImageUrl}
                displayName={photo.uploaderDisplayName}
                size={44}
              />
              <div className="min-w-0">
                <div className="truncate text-[15px] font-bold group-hover:underline">
                  {photo.uploaderDisplayName}
                </div>
                <div className="truncate text-[13px] text-ink-400">@{photo.uploaderUsername}</div>
              </div>
            </Link>
          </div>

          {photo.caption && (
            <p className="whitespace-pre-wrap">{photo.caption}</p>
          )}

          {(photo.taggedPlayers ?? []).length > 0 && (
            <div className="space-y-2">
              <h2>In this photo</h2>
              <div className="flex flex-wrap gap-2">
                {photo.taggedPlayers.map(p => (
                  <Link
                    key={p.id}
                    to={`/players/${p.id}`}
                    className="inline-flex max-w-full items-center gap-2 rounded-md bg-ink-850 px-2 py-1 text-[13px] font-semibold hover:underline"
                  >
                    <PlayerAvatar id={p.id} image={p.profileImageUrl} displayName={p.displayName || p.username} size={22} />
                    <span className="truncate">{p.displayName || p.username}</span>
                  </Link>
                ))}
              </div>
            </div>
          )}

          <dl className="divide-y divide-ink-800 border-y border-ink-800">
            {photo.roomName && <Fact label="Room">^{photo.roomName}</Fact>}
            <Fact label="Posted"><span title={absoluteTime(photo.createdAt)}>{relativeTime(photo.createdAt)}</span></Fact>
            <Fact label="Cheers">{num(photo.cheerCount)}</Fact>
            <Fact label="Views">{num(photo.viewCount)}</Fact>
          </dl>
        </aside>
      </div>
    </div>
  );
}

function Fact({ label, children }: { label: string; children: React.ReactNode }) {
  return <div className="flex justify-between gap-3 py-2"><dt className="text-ink-400">{label}</dt><dd className="text-right font-semibold">{children}</dd></div>;
}
