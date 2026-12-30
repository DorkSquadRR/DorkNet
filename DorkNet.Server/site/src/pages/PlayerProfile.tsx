import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router';
import { get } from '../lib/api';
import type { SitePhoto, SitePlayerDetail, SiteRoom } from '../lib/types';
import { PlayerAvatar } from '../components/PlayerAvatar';
import { PhotoCard } from '../components/PhotoCard';
import { Loading } from '../components/Panel';
import { Stats } from '../components/Stats';
import { absoluteTime, num, relativeTime } from '../lib/format';
import { RoomCard } from './Rooms';

export function PlayerProfile() {
  const { id } = useParams<{ id: string }>();
  const [player, setPlayer] = useState<SitePlayerDetail | null>(null);
  const [photos, setPhotos] = useState<SitePhoto[] | null>(null);
  const [taggedPhotos, setTaggedPhotos] = useState<SitePhoto[] | null>(null);
  const [rooms, setRooms] = useState<SiteRoom[] | null>(null);
  const [err, setErr] = useState<string | null>(null);

  useEffect(() => {
    if (!id) return;
    setErr(null);
    setPlayer(null);
    setPhotos(null);
    setTaggedPhotos(null);
    setRooms(null);
    get<SitePlayerDetail>(`/players/${id}`)
      .then(setPlayer)
      .catch(e => setErr((e as Error).message));
    get<SitePhoto[]>(`/players/${id}/photos?take=48`).then(setPhotos).catch(() => setPhotos([]));
    get<SitePhoto[]>(`/players/${id}/photos/of?take=48`).then(setTaggedPhotos).catch(() => setTaggedPhotos([]));
    get<SiteRoom[]>(`/players/${id}/rooms?take=24`).then(setRooms).catch(() => setRooms([]));
  }, [id]);

  if (err) return (
    <div className="card max-w-lg p-5">
      <h1>Player not found</h1>
      <p className="mb-4 mt-1 text-ink-400">{err}</p>
      <Link to="/players" className="btn-secondary">Look someone up</Link>
    </div>
  );

  if (!player) return <Loading what="the player" />;

  const name = player.displayName || player.username;
  return (
    <div className="space-y-6">
      <header className="card">
        <div className="flex gap-4 px-4 py-5 sm:px-[18px]">
          <PlayerAvatar id={player.id} image={player.profileImageUrl} displayName={name} size={72} />
          <div className="min-w-0 flex-1">
            <div className="flex flex-wrap items-center gap-x-2.5 gap-y-1">
              <h1>{name}</h1>
              {player.isAdmin     && <span className="badge-admin">Admin</span>}
              {player.isDeveloper && <span className="badge-neutral">Developer</span>}
              {player.isVerified  && <span className="badge-neutral">Verified</span>}
              {player.isJunior    && <span className="badge-junior">Junior</span>}
            </div>
            <div className="text-ink-400">@{player.username}, #{player.id}</div>
            {player.bio && <p className="mt-2 max-w-[72ch] whitespace-pre-wrap">{player.bio}</p>}
          </div>
        </div>
        <Stats className="grid-cols-2 sm:grid-cols-4 xl:grid-cols-7" items={[
          { label: 'Level', value: num(player.level) },
          { label: 'XP', value: num(player.xp) },
          { label: 'Friends', value: num(player.friendCount) },
          { label: 'Photos taken', value: num(player.photosTakenCount ?? player.photoCount) },
          { label: 'Photos of them', value: num(player.photosOfPlayerCount) },
          { label: 'Public rooms', value: num(player.publicRoomCount) },
          { label: 'Joined', value: relativeTime(player.createdAt), title: absoluteTime(player.createdAt) },
        ]} />
      </header>

      <Section title="Photos they took" items={photos} what="photos" empty={`${name} hasn't shared any photos.`}>
        {list => <PhotoGrid photos={list} />}
      </Section>
      <Section title="Photos of them" items={taggedPhotos} what="photos" empty={`Nobody has tagged ${name} in a public photo yet.`}>
        {list => <PhotoGrid photos={list} />}
      </Section>
      <Section title="Public rooms" items={rooms} what="rooms" empty={`${name} hasn't published any public rooms.`}>
        {list => (
          <ul className="grid gap-3.5 sm:grid-cols-2 lg:grid-cols-3 2xl:grid-cols-4">
            {list.map(r => <li key={r.id}><RoomCard room={r} /></li>)}
          </ul>
        )}
      </Section>
    </div>
  );
}

function PhotoGrid({ photos }: { photos: SitePhoto[] }) {
  return <div className="photo-grid">{photos.map(p => <PhotoCard key={p.id} photo={p} />)}</div>;
}

function Section<T>({ title, items, what, empty, children }: {
  title: string;
  items: T[] | null;
  what: string;
  empty: string;
  children: (items: T[]) => React.ReactNode;
}) {
  return (
    <section>
      <h2 className="mb-2.5">{title}</h2>
      {items === null ? <Loading what={what} />
        : items.length === 0 ? <p className="card px-4 py-3.5 text-[13px] text-ink-400 sm:px-[18px]">{empty}</p>
          : children(items)}
    </section>
  );
}
