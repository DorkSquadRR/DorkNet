import { useEffect, useState } from 'react';
import { Link } from 'react-router';
import { get } from '../lib/api';
import { GAME_NAME } from '../lib/build';
import { num, plural, relativeTime } from '../lib/format';
import { sizedPicture, type SitePhoto, type SiteRoom, type SiteStats } from '../lib/types';
import { Empty } from '../components/Empty';
import { Loading, Panel } from '../components/Panel';
import { RoomPicture } from '../components/RoomPicture';
import { Stats } from '../components/Stats';

export function Home() {
  const [stats, setStats] = useState<SiteStats | null>(null);
  useEffect(() => { get<SiteStats>('/stats').then(setStats).catch(() => { /* the page works without the numbers */ }); }, []);
  return (
    <div>
      <section className="card mb-3.5">
        <div className="flex flex-wrap items-end justify-between gap-x-8 gap-y-4 px-4 py-5 sm:px-[18px]">
          <div>
            <h1 className="text-[28px]">DorkNet</h1>
            <p className="mt-1.5 max-w-[60ch] text-[15px] text-ink-300">
              A private server for the {GAME_NAME} version of Rec Room. Look through the photos,
              find friends, and see the rooms the community made.
            </p>
          </div>
          <div className="flex flex-wrap gap-2">
            <Link to="/feed" className="btn-primary">Browse the photos</Link>
            <Link to="/players" className="btn-secondary">Find players</Link>
          </div>
        </div>
        {stats && (
          <Stats items={[
            { label: 'Players', value: num(stats.playerCount) },
            { label: 'Rooms', value: num(stats.roomCount) },
            { label: 'Photos', value: num(stats.photoCount) },
            { label: 'Inventions', value: num(stats.inventionCount) },
          ]} />
        )}
      </section>
      <div className="grid items-start gap-3.5 xl:grid-cols-[1.62fr_1fr]">
        <LatestPhotos />
        <PopularRooms />
      </div>
    </div>
  );
}

function LatestPhotos() {
  const [photos, setPhotos] = useState<SitePhoto[] | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => { get<SitePhoto[]>('/feed?take=8').then(setPhotos).catch(() => setFailed(true)); }, []);
  return (
    <Panel title="Latest photos" aside={<Link to="/feed" className="link">All photos</Link>}>
      {failed && <p role="alert" className="problem">Couldn't load the photos. Reload the page to try again.</p>}
      {!photos && !failed && <Loading what="photos" />}
      {photos?.length === 0 && <Empty title="No photos yet" blurb="Be the first to share one from the in-game camera." />}
      {photos && photos.length > 0 && (
        <ul className="grid grid-cols-2 gap-x-3 gap-y-3.5 pb-1 sm:grid-cols-4">
          {photos.map(p => (
            <li key={p.id}>
              <Link to={`/photo/${p.id}`} className="group block rounded-md">
                <span className="block aspect-[4/3] overflow-hidden rounded-md bg-ink-850">
                  <img src={sizedPicture(p.imageUrl, 480)} alt={p.caption} loading="lazy" className="size-full object-cover" onError={e => { e.currentTarget.style.display = 'none'; }} />
                </span>
                <b className="mt-1.5 block truncate leading-[1.25] group-hover:underline">{p.uploaderDisplayName}</b>
                <span className="block truncate text-[12.5px] text-ink-400">{relativeTime(p.createdAt)}{p.roomName && `, in ^${p.roomName}`}</span>
              </Link>
            </li>
          ))}
        </ul>
      )}
    </Panel>
  );
}

function PopularRooms() {
  const [rooms, setRooms] = useState<SiteRoom[] | null>(null);
  const [failed, setFailed] = useState(false);
  // Most popular first is the search's own order.
  useEffect(() => { get<SiteRoom[]>('/rooms/search?take=6').then(setRooms).catch(() => setFailed(true)); }, []);
  return (
    <Panel title="Popular rooms" aside={<Link to="/rooms" className="link">All rooms</Link>}>
      {failed && <p role="alert" className="problem">Couldn't load the rooms. Reload the page to try again.</p>}
      {!rooms && !failed && <Loading what="rooms" />}
      {rooms?.length === 0 && <Empty title="No rooms yet" blurb="A public room shows up here once a few people have visited it." />}
      <ul className="divide-y divide-ink-800">
        {rooms?.map(r => (
          <li key={r.id} className="flex items-center gap-3 py-2 first:pt-1">
            <RoomPicture image={r.imageUrl} width={160} className="h-[42px] w-[74px] rounded" />
            <span className="min-w-0 flex-1 leading-[1.3]">
              <b className="block truncate">^{r.name}</b>
              <span className="block truncate text-[13px] text-ink-400">{r.description || 'No description'}</span>
            </span>
            <span className="shrink-0 text-[13px] text-ink-400">{plural(r.visitCount, 'visit')}</span>
          </li>
        ))}
      </ul>
    </Panel>
  );
}
