import { useEffect, useMemo, useState } from 'react';
import { get } from '../lib/api';
import type { SiteRoom } from '../lib/types';
import { Empty } from '../components/Empty';
import { PageHeader } from '../components/PageHeader';
import { Loading } from '../components/Panel';
import { RoomPicture } from '../components/RoomPicture';
import { plural } from '../lib/format';

export function Rooms() {
  const [q, setQ] = useState('');
  const [rows, setRows] = useState<SiteRoom[] | null>(null);
  const [loading, setLoading] = useState(false);

  const debounce = useMemo(() => {
    let t: number | undefined;
    return (value: string) => {
      window.clearTimeout(t);
      t = window.setTimeout(() => {
        setLoading(true);
        get<SiteRoom[]>(`/rooms/search?q=${encodeURIComponent(value.trim())}&take=40`)
          .then(setRows).catch(() => setRows([])).finally(() => setLoading(false));
      }, 200);
    };
  }, []);

  useEffect(() => { debounce(q); }, [q, debounce]);

  return (
    <div>
      <PageHeader title="Rooms" note="Most popular first" />

      <input
        type="search"
        value={q}
        onChange={e => setQ(e.target.value)}
        aria-label="Room name or description"
        placeholder="Room name or description"
        className="input mb-3.5 max-w-[460px]"
      />

      {(!rows || (loading && rows.length === 0)) && <Loading what="rooms" />}

      {!loading && rows && rows.length === 0 && (
        <Empty className="card py-10" title="No rooms match" blurb="Try a shorter or different name." />
      )}

      {rows && rows.length > 0 && (
        <ul className="grid gap-3.5 sm:grid-cols-2 lg:grid-cols-3 2xl:grid-cols-4">
          {rows.map(r => <li key={r.id}><RoomCard room={r} /></li>)}
        </ul>
      )}
    </div>
  );
}

export function RoomCard({ room }: { room: SiteRoom }) {
  return (
    <div className="card h-full overflow-hidden">
      <RoomPicture image={room.imageUrl} width={640} className="aspect-video w-full" />
      <div className="px-4 py-3">
        <div className="flex items-center gap-2">
          <b className="truncate text-[15px]">^{room.name}</b>
          {room.isAGRoom && <span className="badge-neutral">Rec Room Original</span>}
        </div>
        {room.description && <p className="mt-0.5 line-clamp-2 text-ink-300">{room.description}</p>}
        <p className="mt-1.5 text-[13px] text-ink-400">
          {plural(room.visitCount, 'visit')} by {plural(room.visitorCount, 'player')}{room.cheerCount > 0 && `, ${plural(room.cheerCount, 'cheer')}`}
        </p>
      </div>
    </div>
  );
}
