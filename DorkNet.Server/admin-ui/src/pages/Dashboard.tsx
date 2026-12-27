import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router';
import { get } from '../lib/api';
import { imageCdnUrl, type Stats } from '../lib/types';
import { absoluteTime, relativeTime } from '../lib/format';
import { ArrowLeft, RefreshCw } from '../components/Icons';
import { PlayerPanel } from './Players';

type Online = Stats['players']['online'][number];

interface RoomGroup {
  key: string;
  room: Online['currentRoom'];
  players: Online[];
}

// Live: who is online right now, grouped by the room instance they're in,
// with the selected player's account and moderation tools beside the list.
// The selection lives in ?player= so a phone can show the list and the
// player as two screens with working back navigation.
export function Dashboard() {
  const [stats, setStats] = useState<Stats | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [params, setParams] = useSearchParams();
  const location = useLocation();
  const navigate = useNavigate();
  const selected = Number(params.get('player')) || null;

  // The refresh button and post-moderation refreshes can overlap a poll
  // when /stats is slow. Each answer is applied only if it is newer than
  // the one on screen, so an older response never replaces a newer one but
  // slow responses still land. Polling itself waits for the last request.
  const started = useRef(0);
  const applied = useRef(0);
  const inFlight = useRef(0);
  const load = useCallback(async () => {
    const seq = ++started.current;
    inFlight.current++;
    setLoading(true);
    try {
      const next = await get<Stats>('/stats');
      if (seq > applied.current) {
        applied.current = seq;
        setStats(next);
        setErr(null);
      }
    } catch (e) {
      if (seq > applied.current) {
        applied.current = seq;
        setErr((e as Error).message);
      }
    } finally {
      inFlight.current--;
      if (inFlight.current === 0) setLoading(false);
    }
  }, []);

  useEffect(() => {
    load();
    const id = window.setInterval(() => { if (inFlight.current === 0) load(); }, 10_000);
    return () => window.clearInterval(id);
  }, [load]);

  // Opening a player from the list adds one history entry (so a phone's
  // back button returns to the list); switching between players replaces it.
  const select = (id: number | null) => {
    const next = new URLSearchParams(params);
    if (id === null) next.delete('player');
    else next.set('player', String(id));
    // Switching players keeps the entry's "opened from the list" marker so
    // the phone's Live link still steps straight back to the list.
    const state = id === null ? undefined : selected === null ? { fromList: true } : location.state;
    setParams(next, { replace: selected !== null, state });
  };
  // The selection and how to clear it, as of the latest render; null once this
  // page is gone. Removing an account can finish after the admin has picked
  // someone else, changed the URL or left.
  const live = useRef<{ id: number | null; clear: () => void } | null>(null);
  useEffect(() => {
    live.current = { id: selected, clear: () => select(null) };
    return () => { live.current = null; };
  });
  const back = () => {
    if ((location.state as { fromList?: boolean } | null)?.fromList) navigate(-1);
    else select(null);
  };

  const online = stats?.players.online ?? [];
  const groups = useMemo(() => groupByRoom(online), [online]);
  const inRooms = groups.filter(g => g.room).length;
  const selectedOnline = online.find(p => p.id === selected);

  return (
    <div className="grid h-full grid-rows-[minmax(0,1fr)] md:grid-cols-[48%_52%] lg:grid-cols-[54%_46%] xl:grid-cols-[56%_44%]">
      {/* Player list */}
      <section className={`min-h-0 flex-col overflow-y-auto px-4 pt-5 lg:px-8 lg:pt-6 md:flex ${selected ? 'hidden' : 'flex'}`} aria-label="Online players">
        <div className="pb-4">
          <div className="flex items-baseline gap-2">
            <h1 className="text-ink-50">{stats ? `${stats.players.onlineNow} online` : 'Online'}</h1>
            {stats && <span className="text-[13px] text-ink-400">in {inRooms} {inRooms === 1 ? 'room' : 'rooms'}</span>}
            <button
              onClick={load}
              disabled={loading}
              className="ml-auto rounded-[5px] p-1 text-ink-400 hover:bg-ink-850 hover:text-ink-100"
              aria-label="Refresh"
              title={stats ? `Updated ${new Date(stats.serverTime).toLocaleTimeString()}` : 'Refresh'}
            >
              <RefreshCw className={loading ? 'animate-spin' : ''} />
            </button>
          </div>
          {stats && (
            <div className="mt-1 flex flex-wrap gap-x-3 gap-y-0.5 text-[13px] text-ink-400">
              <span>{stats.players.total.toLocaleString()} accounts</span>
              <span>{stats.players.newToday} new today</span>
              <Link to="/players?tab=reports" className="font-semibold text-brand-300 hover:underline">
                {stats.moderation.openReports} open {stats.moderation.openReports === 1 ? 'report' : 'reports'}
              </Link>
              <Link to="/players?tab=bans" className="hover:text-ink-100 hover:underline">{stats.players.bannedNow} banned</Link>
            </div>
          )}
        </div>

        {err && (
          <div role="status" className="mb-4 rounded-md border border-danger/40 px-3 py-2 text-[13px] text-danger">
            {stats ? `Couldn't refresh the list: ${err.trim()}. Showing players from ${new Date(stats.serverTime).toLocaleTimeString()}.` : `Couldn't load the list: ${err}`}
          </div>
        )}
        {!stats && !err && <div className="px-4 py-8 text-[13px] text-ink-400">Loading…</div>}
        {stats && online.length === 0 && (
          <div className="px-4 py-8 text-[13px] text-ink-400">Nobody is online right now.</div>
        )}

        <div className="pb-4">
          {groups.map(g => (
            <div key={g.key} className="mb-4">
              <RoomBanner group={g} compact={inRooms >= 8} />
              {g.players.map(p => {
                const on = p.id === selected;
                return (
                  <button
                    key={p.id}
                    type="button"
                    onClick={() => select(p.id)}
                    aria-current={on ? 'true' : undefined}
                    className={`flex w-full items-center gap-2 rounded-lg px-3 min-h-12 text-left text-[15px] font-semibold md:min-h-11 ${
                      on ? 'bg-sel text-brand-300 shadow-[inset_4px_0_0_rgb(var(--brand-500))]' : 'hover:bg-ink-850'
                    }`}
                  >
                    <span className="min-w-0 flex-1 truncate">
                      {p.displayName || p.username}
                      {p.isAdmin && <span className="ml-2 text-xs text-brand-300">admin</span>}
                      {p.isJunior && <span className="ml-2 text-xs text-warn">junior</span>}
                    </span>
                    <span className="text-[13px] font-normal tabular-nums text-ink-400" title="Level">Level {p.level}</span>
                    <span className="w-16 text-right font-normal text-[13px] text-ink-400" title={absoluteTime(p.lastSeenAt)}>{shortAgo(p.lastSeenAt)}</span>
                  </button>
                );
              })}
            </div>
          ))}
        </div>
      </section>

      {/* Selected player */}
      <section className={`min-h-0 overflow-y-auto bg-ink-850 md:block ${selected ? 'block' : 'hidden'}`} aria-label="Player">
        {selected ? (
          <div className="mx-auto max-w-3xl px-4 py-4 lg:px-8 lg:py-7">
            <button onClick={back} className="mb-3 inline-flex items-center gap-1.5 text-[14px] text-brand-300 md:hidden">
              <ArrowLeft /> Live
            </button>
            <PlayerPanel
              key={selected}
              id={selected}
              online={stats ? !!selectedOnline : undefined}
              whereabouts={selectedOnline?.currentRoom ? (
                <>in <Link to={`/rooms/${selectedOnline.currentRoom.roomId}`} className="text-brand-300 hover:underline">{selectedOnline.currentRoom.name}</Link></>
              ) : undefined}
              onChanged={load}
              onDeleted={() => { if (live.current?.id === selected) live.current.clear(); load(); }}
            />
          </div>
        ) : (
          <div className="flex h-full items-center justify-center px-6 text-center text-[13.5px] text-ink-400">
            Pick a player to see their account and moderation tools.
          </div>
        )}
      </section>
    </div>
  );
}

function groupByRoom(online: Online[]): RoomGroup[] {
  const map = new Map<string, RoomGroup>();
  for (const p of online) {
    const r = p.currentRoom;
    const key = r ? `${r.roomId}:${r.subRoomId}:${r.roomInstanceId}` : 'none';
    let g = map.get(key);
    if (!g) { g = { key, room: r, players: [] }; map.set(key, g); }
    g.players.push(p);
  }
  const groups = [...map.values()];
  for (const g of groups) {
    g.players.sort((a, b) => (a.displayName || a.username).localeCompare(b.displayName || b.username));
  }
  // Busiest rooms first; players outside a room last.
  return groups.sort((a, b) => {
    if (!a.room !== !b.room) return a.room ? -1 : 1;
    return b.players.length - a.players.length;
  });
}

// "4 min ago" is too wide for the list column; "4m" is enough.
function shortAgo(iso: string | null | undefined): string {
  const r = relativeTime(iso);
  if (r === 'just now') return 'now';
  return r.replace(/ ago$/, '').replace(/ (sec|min|hr|day|wk|mo|yr)$/, (_, u: string) => ({ sec: 's', min: 'm', hr: 'h', day: 'd', wk: 'w', mo: 'mo', yr: 'y' } as Record<string, string>)[u]);
}

// The illustration and colour follow the room id, not its place in the list,
// so a room keeps its look when the busiest-first order changes.
function RoomBanner({ group, compact }: {
  group: RoomGroup;
  compact: boolean;
}) {
  const { room, players } = group;
  const url = imageCdnUrl(room?.imageName);
  const [failed, setFailed] = useState<string | null>(null);
  return (
    <div className={`room-banner ${room ? `scene-${room.roomId % 3}` : 'scene-none'} ${compact ? 'compact' : ''}`}>
      {url && url !== failed && (
        <img src={url} alt="" loading="lazy" onError={() => setFailed(url)} />
      )}
      {room ? (
        <Link to={`/rooms/${room.roomId}`} className="truncate hover:underline" title={room.name}>{room.name}</Link>
      ) : <span>Not in a room</span>}
      {room && <small>{[room.photonRegionId, room.isPrivate && 'private'].filter(Boolean).join(', ')}</small>}
      <b>{players.length}{room && room.maxCapacity > 0 ? ` / ${room.maxCapacity}` : ''}</b>
    </div>
  );
}
