import { useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { api, post } from '../lib/api';
import { announceChange, useChanges } from '../lib/changes';
import { num } from '../lib/format';
import { plural } from '../lib/ops';
import { RoomPicture } from '../components/RoomPicture';
import type { Instance, Room } from '../lib/types';
import { useLive } from '../lib/useLive';
import { Confirm } from '../components/Confirm';
import { Empty } from '../components/Empty';
import { Search, Upload } from '../components/Icons';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError } from '../components/Panel';
import { PurgeRoomDialog } from '../components/PurgeRoom';
import { Segmented } from '../components/Segmented';
import { Status } from '../components/Status';
import { useToast } from '../components/Toast';

type Kind = 'all' | 'custom' | 'original' | 'dorm' | 'archived';
const KINDS: Array<{ key: Kind; label: string }> = [
  { key: 'all', label: 'All' }, { key: 'custom', label: 'Made by players' }, { key: 'original', label: 'Rec Room originals' },
  { key: 'dorm', label: 'Dorms' }, { key: 'archived', label: 'Archived' },
];
const SYSTEM_ACCOUNT = 1;
const PAGE = 50;

// IsAGRoom alone doesn't make an original: copies players made of one used
// to keep the mark. The system account owns the real ones.
const kindOf = (r: Room): 'dorm' | 'original' | 'custom' =>
  r.isDormRoom ? 'dorm' : r.creatorPlayerId === SYSTEM_ACCOUNT ? 'original' : 'custom';
const KIND_NAMES = { dorm: 'Dorm', original: 'Rec Room original', custom: 'Made by a player' };

export function Rooms() {
  const toast = useToast();
  const [params, setParams] = useSearchParams();
  const kind = KINDS.find(k => k.key === params.get('kind'))?.key ?? 'all';
  const query = params.get('query') ?? '';
  const page = Math.max(1, Number(params.get('page')) || 1);
  const set = (patch: Record<string, string>) => setParams(p => {
    const next = new URLSearchParams(p);
    next.delete('page');
    for (const [k, v] of Object.entries(patch)) { if (v) next.set(k, v); else next.delete(k); }
    return next;
  }, { replace: true });
  const { data, error, refresh } = useLive<Room[]>('/rooms');
  const live = useLive<Instance[]>('/instances', 20_000);
  useChanges(() => { void refresh(); void live.refresh(); });
  const [archiving, setArchiving] = useState<Room | null>(null);
  const [purging, setPurging] = useState<Room | null>(null);

  const inside = new Map<number, number>();
  live.data?.forEach(i => inside.set(i.roomId, (inside.get(i.roomId) ?? 0) + i.participants.length));
  const words = query.trim().toLowerCase().replace(/^\^/, '');
  const found = (data ?? []).filter(r =>
    (kind === 'all' || (kind === 'archived' ? r.state === 1 : kindOf(r) === kind))
    && (!words || r.name.toLowerCase().includes(words) || (r.creatorName ?? '').toLowerCase().includes(words) || String(r.id) === words));
  const pages = Math.max(1, Math.ceil(found.length / PAGE));
  const at = Math.min(page, pages);
  const shown = found.slice((at - 1) * PAGE, at * PAGE);

  const restore = async (r: Room) => {
    try { await post(`/rooms/${r.id}/restore`); toast.push(`${r.name} is back.`, 'success'); }
    catch (e) { toast.push(`${r.name} wasn't restored: ${(e as Error).message}`, 'error'); }
    announceChange();
  };

  return (
    <div>
      <PageHeader title="All rooms" note={data && plural(data.length, 'room')} actions={<Link to="/import-room" className="btn-primary"><Upload /> Import a room</Link>} />
      {error && <LoadError what="the rooms" error={error} onRetry={refresh} className="mb-3.5" />}
      {live.error && <LoadError what="who is in which room" error={live.error} onRetry={live.refresh} className="mb-3.5" />}
      <div className="card overflow-hidden">
        <div className="flex flex-wrap items-center gap-2 px-3 py-3 sm:px-3.5">
          <div className="relative w-full sm:w-[280px]">
            <Search className="pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-ink-400" />
            <input type="search" value={query} onChange={e => set({ query: e.target.value })} placeholder="Name, owner or room number" aria-label="Find a room" className="input !pl-8" />
          </div>
          <Segmented label="Kind of room" options={KINDS} value={kind} onChange={k => set({ kind: k === 'all' ? '' : k })} />
          {data && (words || kind !== 'all') && <span className="text-[13px] text-ink-400 sm:ml-auto">{plural(found.length, 'room')}</span>}
        </div>
        {!data && !error && <Loading what="rooms" />}
        {data && found.length === 0 && <Empty title="No rooms found" blurb={words ? 'Try part of the name, or another kind.' : undefined} />}
        {shown.length > 0 && (
          <div className="table-scroll">
            <table className="data min-w-[760px]">
              <thead><tr><th>Room</th><th>Kind</th><th>Owner</th><th className="num">Visits</th><th className="num">Saved versions</th><th>Now</th><th><span className="sr-only">Actions</span></th></tr></thead>
              <tbody>
                {shown.map(r => (
                  <tr key={r.id} className="table-row-hover">
                    <td>
                      <Link to={`/rooms/${r.id}`} className="flex items-center gap-3">
                        <RoomPicture name={r.imageName} width={180} className="h-9 w-14 rounded" />
                        <span><b className="hover:underline">{r.name}</b><span className="block text-[13px] text-ink-400">#{r.id}</span></span>
                      </Link>
                    </td>
                    <td>{KIND_NAMES[kindOf(r)]}{r.state === 1 && <span className="badge-junior ml-2">Archived</span>}</td>
                    <td>{r.creatorPlayerId === SYSTEM_ACCOUNT ? <span className="text-ink-400">The server</span> : r.creatorPlayerId ? <Link to={`/players/${r.creatorPlayerId}`} className="hover:underline">{r.creatorName ?? `#${r.creatorPlayerId}`}</Link> : '—'}</td>
                    <td className="num">{num(r.visitCount)}</td>
                    <td className="num">{num(r.blobCount)}</td>
                    <td className="whitespace-nowrap">{inside.get(r.id) ? <Status kind="ok">{plural(inside.get(r.id)!, 'player')}</Status> : <span className="text-ink-400">{live.data ? 'Empty' : live.error ? 'Unknown' : 'Loading…'}</span>}</td>
                    <td className="num whitespace-nowrap">
                      {r.state === 1
                        ? <button type="button" className="btn-secondary btn-sm" onClick={() => restore(r)} aria-label={`Restore ${r.name}`}>Restore</button>
                        : <button type="button" className="btn-secondary btn-sm" onClick={() => setArchiving(r)} aria-label={`Archive ${r.name}`}>Archive…</button>}{' '}
                      {kindOf(r) !== 'original' && <button type="button" className="btn-warn btn-sm" onClick={() => setPurging(r)} aria-label={`Delete ${r.name}`}>Delete…</button>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {pages > 1 && (
          <div className="flex items-center justify-end gap-2 border-t border-ink-800 px-3.5 py-2.5">
            <span className="mr-2 text-[13px] text-ink-400">Page {at} of {pages}</span>
            <button type="button" className="btn-secondary btn-sm" disabled={at === 1} onClick={() => set({ page: String(at - 1) })}>Previous</button>
            <button type="button" className="btn-secondary btn-sm" disabled={at === pages} onClick={() => set({ page: String(at + 1) })}>Next</button>
          </div>
        )}
      </div>
      <Confirm
        open={!!archiving}
        onClose={() => setArchiving(null)}
        title={`Archive ${archiving?.name}`}
        body="Players won't find it any more. Nothing is deleted, and you can restore it here."
        confirmLabel="Archive"
        destructive
        onConfirm={async () => {
          try { await api(`/rooms/${archiving!.id}`, { method: 'DELETE', body: { Reason: 'admin' } }); toast.push(`${archiving!.name} is archived.`, 'success'); }
          catch (e) { toast.push(`${archiving!.name} wasn't archived: ${(e as Error).message}`, 'error'); }
          announceChange();
        }}
      />
      {purging && <PurgeRoomDialog room={purging} onClose={() => setPurging(null)} onDeleted={() => void refresh()} />}
    </div>
  );
}
