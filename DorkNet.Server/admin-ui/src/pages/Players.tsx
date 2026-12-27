import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { useChanges } from '../lib/changes';
import { absoluteTime, num, relativeTime, shortDate } from '../lib/format';
import { isBanned, nameOf, plural, type PlayerRow, type PlayerSort, type PlayersTable, type PlayerView } from '../lib/ops';
import { useActiveInView } from '../lib/useActiveInView';
import { useLive } from '../lib/useLive';
import { Empty } from '../components/Empty';
import { Search } from '../components/Icons';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError } from '../components/Panel';
import { usePlayerActions, type ActionKind, type Target } from '../components/PlayerActions';
import { PlayerCell } from '../components/PlayerAvatar';
import { Status } from '../components/Status';

const VIEWS: Array<{ key: PlayerView; label: string; empty: string }> = [
  { key: 'online', label: 'Online', empty: 'Nobody is online' },
  { key: 'everyone', label: 'Everyone', empty: 'No accounts yet' },
  { key: 'new', label: 'New this week', empty: 'No new accounts this week' },
  { key: 'reported', label: 'Reported', empty: 'Nobody has an open report' },
  { key: 'banned', label: 'Banned', empty: 'Nobody is banned' },
  { key: 'admins', label: 'Admins', empty: 'No admins' },
];
const LEVELS: Array<{ key: string; label: string; min?: number; max?: number }> = [
  { key: '', label: 'any' },
  { key: '1-4', label: '1 to 4', max: 4 },
  { key: '5-19', label: '5 to 19', min: 5, max: 19 },
  { key: '20-39', label: '20 to 39', min: 20, max: 39 },
  { key: '40', label: '40 and up', min: 40 },
];
const JOINED = [['', 'any time'], ['1', 'last 24 hours'], ['7', 'last 7 days'], ['30', 'last 30 days'], ['365', 'last year']] as const;
// Which way round is useful first: names from A, everything else from the top.
const STARTS_UP: Partial<Record<PlayerSort, boolean>> = { name: true };
const PAGE = 25;

export const asTarget = (p: PlayerRow): Target => ({
  id: p.id, username: p.username, name: nameOf(p), isAdmin: p.isAdmin, online: p.online, bannedUntil: p.bannedUntil, roomName: p.roomName,
});

export function Players() {
  const act = usePlayerActions();
  const [params, setParams] = useSearchParams();
  const view = VIEWS.find(v => v.key === params.get('view')) ?? VIEWS[params.get('query') && !params.get('view') ? 1 : 0];
  const query = params.get('query') ?? '';
  const room = params.get('room') ?? '';
  const level = LEVELS.find(l => l.key === (params.get('level') ?? '')) ?? LEVELS[0];
  const joined = params.get('joined') ?? '';
  const sort = (params.get('sort') as PlayerSort | null) ?? (view.key === 'online' || view.key === 'reported' ? 'reports' : view.key === 'new' ? 'joined' : 'seen');
  const up = params.get('up') === null ? !!STARTS_UP[sort] : params.get('up') === '1';
  const page = Math.max(1, Number(params.get('page')) || 1);

  // Everything about the list lives in the address, so Back returns to it
  // after opening a player.
  const set = (patch: Record<string, string | null>, keepPage = false) => {
    setParams(now => {
      const next = new URLSearchParams(now);
      if (!keepPage) next.delete('page');
      for (const [k, v] of Object.entries(patch)) { if (v) next.set(k, v); else next.delete(k); }
      return next;
    }, { replace: true });
  };

  const [text, setText] = useState(query);
  const typed = useRef(query);
  // A view or filter chosen while the text waits must not be undone by it.
  const find = useRef((_: string) => {});
  find.current = words => { typed.current = words; set({ query: words || null, view: view.key }); };
  // The address can change under the box too (Back, a link).
  useEffect(() => { if (query !== typed.current) { typed.current = query; setText(query); } }, [query]);
  useEffect(() => {
    if (text.trim() === typed.current) return;
    const t = window.setTimeout(() => find.current(text.trim()), 250);
    return () => window.clearTimeout(t);
  }, [text]);

  const path = new URLSearchParams({ view: view.key, sort, ascending: String(up), skip: String((page - 1) * PAGE), take: String(PAGE) });
  if (query) path.set('query', query);
  if (room) path.set('roomId', room);
  if (level.min) path.set('minLevel', String(level.min));
  if (level.max) path.set('maxLevel', String(level.max));
  if (joined) path.set('joinedDays', joined);
  const { data, error, stale, refresh } = useLive<PlayersTable>(`/players/table?${path}`, 15_000);
  useChanges(refresh);

  // Chosen players stay chosen across pages and filters until cleared.
  const [chosen, setChosen] = useState<ReadonlyMap<number, PlayerRow>>(new Map());
  // Kept fresh, so an action knows who has gone offline since.
  useEffect(() => {
    if (!data) return;
    setChosen(now => now.size === 0 ? now : new Map([...now].map(([id, p]) => [id, data.rows.find(r => r.id === id) ?? p])));
  }, [data]);
  const toggle = (rows: PlayerRow[], on: boolean) => setChosen(now => {
    const next = new Map(now);
    rows.forEach(r => { if (on) next.set(r.id, r); else next.delete(r.id); });
    return next;
  });
  const bulk = (kind: ActionKind) => act(kind, [...chosen.values()].map(asTarget), () => setChosen(new Map()));

  const rows = data?.rows ?? [];
  const allChosen = rows.length > 0 && rows.every(r => chosen.has(r.id));
  const someChosen = rows.some(r => chosen.has(r.id));
  const filtered = !!(query || room || level.key || joined);
  const pages = data ? Math.max(1, Math.ceil(data.total / PAGE)) : 1;
  // People leave while the list is open: don't get stuck past the end.
  useEffect(() => { if (data && !stale && page > pages) set({ page: pages > 1 ? String(pages) : null }, true); }, [data, stale, page, pages]); // eslint-disable-line react-hooks/exhaustive-deps

  const header = (key: PlayerSort, label: string, num = false) => (
    <th className={num ? 'num' : ''} aria-sort={sort === key ? (up ? 'ascending' : 'descending') : undefined}>
      <button type="button" onClick={() => set({ sort: key, up: sort === key ? (up ? '0' : '1') : null })} className={`hover:text-ink-50 ${sort === key ? 'text-ink-50' : ''}`}>
        {label}<span aria-hidden="true" className="ml-1 inline-block w-2">{sort === key ? (up ? '↑' : '↓') : ''}</span>
      </button>
    </th>
  );
  const strip = useActiveInView<HTMLDivElement>(view.key);

  return (
    <div>
      <PageHeader
        title="Players"
        note={data && plural(data.counts.everyone, 'account')}
        actions={<>
          <button type="button" className="btn-secondary" onClick={() => act('password', [])}>Reset a password…</button>
          <button type="button" className="btn-primary" onClick={() => act('give', [])}>Give an item to…</button>
        </>}
      />
      <div className="card overflow-hidden">
        <div ref={strip} role="group" aria-label="Which players" className="flex gap-1 overflow-x-auto border-b border-ink-800 px-2 pt-2 sm:px-3.5">
          {VIEWS.map(v => (
            <button
              key={v.key}
              type="button"
              aria-current={v.key === view.key ? 'true' : undefined}
              // A chosen order belongs to its view; the new one starts with its own.
              onClick={() => set({ view: v.key, sort: null, up: null, room: v.key === 'online' ? room : null })}
              className={`whitespace-nowrap px-3 pb-2.5 pt-2 focus-visible:-outline-offset-2 ${v.key === view.key ? 'font-bold shadow-[inset_0_-3px_rgb(var(--brand-300))]' : 'font-medium text-ink-400 hover:text-ink-50'}`}
            >
              {v.label} <span className="text-[13px] font-normal text-ink-400">{data ? num(data.counts[v.key]) : ''}</span>
            </button>
          ))}
        </div>
        <div className="flex flex-wrap items-center gap-2 px-3 py-3 sm:px-3.5">
          <div className="relative w-full sm:w-[280px]">
            <Search className="pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-ink-400" />
            <input value={text} onChange={e => setText(e.target.value)} type="search" placeholder="Name or account number" aria-label="Find a player" className="input !pl-8" />
          </div>
          {(view.key === 'online' || room) && (
            <Filter label="Room" value={room} onChange={v => set({ room: v })} options={[['', 'any'], ...(data?.liveRooms ?? []).map(r => [String(r.id), r.name] as const),
              ...(room && data && !data.liveRooms.some(r => String(r.id) === room) ? [[room, 'now empty'] as const] : [])]} />
          )}
          <Filter label="Level" value={level.key} onChange={v => set({ level: v })} options={LEVELS.map(l => [l.key, l.label] as const)} />
          <Filter label="Joined" value={joined} onChange={v => set({ joined: v })} options={JOINED} />
          {filtered && <button type="button" className="btn-ghost" onClick={() => { typed.current = ''; setText(''); set({ query: null, room: null, level: null, joined: null }); }}>Clear filters</button>}
        </div>
        {error && <LoadError what="the players" error={error} onRetry={refresh} className="mx-3 mb-3" />}
        {chosen.size > 0 && (
          <div className="flex flex-wrap items-center gap-2 bg-[rgb(var(--bulk))] px-3.5 py-2 text-white" role="region" aria-label="Chosen players">
            <b className="mr-2" role="status">{plural(chosen.size, 'player')} selected</b>
            {([['kick', 'Kick…'], ['move', 'Move to a room…'], ['give', 'Give an item…'], ['ban', 'Ban…']] as const).map(([kind, label]) => (
              <button key={kind} type="button" className="btn-secondary btn-sm" onClick={() => bulk(kind)}>{label}</button>
            ))}
            <button type="button" className="ml-auto font-semibold hover:underline focus-visible:outline-white" onClick={() => setChosen(new Map())}>Clear selection</button>
          </div>
        )}
        {!data && !error && <Loading what="players" />}
        {data && rows.length === 0 && (
          <Empty
            title={filtered ? 'No players match' : view.empty}
            blurb={query && view.key !== 'everyone' ? 'Only this list was searched.' : undefined}
            cta={query && view.key !== 'everyone' ? <button type="button" className="btn-secondary" onClick={() => set({ view: 'everyone', room: null, sort: null, up: null })}>Search everyone</button> : undefined}
          />
        )}
        {rows.length > 0 && (
          <div className={`table-scroll ${stale ? 'opacity-60' : ''}`}>
            <table className="data min-w-[860px]">
              <thead>
                <tr>
                  <th className="w-11">
                    <input
                      type="checkbox"
                      aria-label="Select everyone on this page"
                      checked={allChosen}
                      ref={el => { if (el) el.indeterminate = someChosen && !allChosen; }}
                      onChange={e => toggle(rows, e.target.checked)}
                      className="block"
                    />
                  </th>
                  {header('name', 'Player')}
                  {header('seen', 'Now in')}
                  {header('reports', 'Watch out for')}
                  {header('level', 'Level', true)}
                  {header('tokens', 'Tokens', true)}
                  {header('joined', 'Joined')}
                  <th><span className="sr-only">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                {rows.map(p => (
                  <tr key={p.id} className={chosen.has(p.id) ? 'bg-sel' : 'table-row-hover'}>
                    <td><input type="checkbox" className="block" aria-label={`Select ${nameOf(p)}`} checked={chosen.has(p.id)} onChange={e => toggle([p], e.target.checked)} /></td>
                    <td><PlayerCell id={p.id} username={p.username} name={nameOf(p)} image={p.profileImageName} /></td>
                    <td><Whereabouts p={p} /></td>
                    <td><Flags p={p} /></td>
                    <td className="num">{p.level}</td>
                    <td className="num">{num(p.tokens)}</td>
                    <td className="whitespace-nowrap" title={absoluteTime(p.createdAt)}>{shortDate(p.createdAt)}</td>
                    <td className="num"><Link to={`/players/${p.id}`} className="btn-secondary btn-sm">Open</Link></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {data && data.total > 0 && (
          <div className="flex items-center justify-between gap-3 border-t border-ink-800 px-3.5 py-2.5">
            <span className="text-[13px] text-ink-400">{num((page - 1) * PAGE + 1)} to {num(Math.min(page * PAGE, data.total))} of {num(data.total)}</span>
            {pages > 1 && (
              <span className="flex gap-1.5">
                <button type="button" className="btn-secondary btn-sm" disabled={page <= 1} onClick={() => set({ page: page > 2 ? String(page - 1) : null }, true)}>Previous</button>
                <button type="button" className="btn-secondary btn-sm" disabled={page >= pages} onClick={() => set({ page: String(page + 1) }, true)}>Next</button>
              </span>
            )}
          </div>
        )}
      </div>
    </div>
  );
}

// "Level: any". A real select under a button-like label.
function Filter({ label, value, options, onChange }: { label: string; value: string; options: ReadonlyArray<readonly [string, string]>; onChange: (v: string) => void }) {
  return (
    <select aria-label={label} value={value} onChange={e => onChange(e.target.value)} className={`input !w-auto max-w-[220px] font-semibold ${value ? '!bg-tint text-tint-text' : ''}`}>
      {options.map(([v, text]) => <option key={v} value={v}>{label}: {text}</option>)}
    </select>
  );
}

function Whereabouts({ p }: { p: PlayerRow }) {
  if (p.online) {
    return <Status kind="ok">{p.roomId && p.roomName ? <Link to={`/rooms/${p.roomId}`} className="text-sm font-medium text-ink-50 hover:underline">{p.roomName}</Link> : <span className="text-sm font-medium text-ink-50">Online</span>}</Status>;
  }
  return <span className="whitespace-nowrap text-ink-400" title={absoluteTime(p.lastSeenAt)}>{p.lastSeenAt ? `Seen ${relativeTime(p.lastSeenAt)}` : 'Never signed in'}</span>;
}

function Flags({ p }: { p: PlayerRow }) {
  return (
    <span className="flex flex-wrap gap-1.5">
      {isBanned(p.bannedUntil) && <span className="badge-banned" title={`Until ${absoluteTime(p.bannedUntil)}`}>Banned</span>}
      {p.reports > 0 && <Link to={`/reports?about=player-${p.id}`} className={p.reports > 1 ? 'badge-banned hover:underline' : 'badge-junior hover:underline'}>{plural(p.reports, 'report')}</Link>}
      {Date.now() - new Date(p.createdAt).getTime() < 7 * 86_400_000 && <span className="badge-admin">New</span>}
      {p.isJunior && <span className="badge-junior">Junior</span>}
      {p.isAdmin && <span className="badge-neutral">Admin</span>}
      {p.isDeveloper && <span className="badge-neutral">Developer</span>}
      {p.isCommunityTeam && <span className="badge-neutral">Community team</span>}
    </span>
  );
}
