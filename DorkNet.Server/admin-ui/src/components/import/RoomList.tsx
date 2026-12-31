import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { get } from '../../lib/api';
import { clip, fileSize, shortDate } from '../../lib/format';
import { plural } from '../../lib/ops';
import { placeOf, sourceQuery, type ArchiveStatus, type ListedRoom, type RoomPage, type Show } from '../../lib/roomArchive';
import { useLive } from '../../lib/useLive';
import { Empty } from '../Empty';
import { Search } from '../Icons';
import { Loading, LoadError } from '../Panel';
import { Segmented } from '../Segmented';
import { useToast } from '../Toast';
import { ImportDialog, type Chosen } from './ImportDialog';
import { NeedBadges } from './NeedBadges';
import { RoomDetailsDialog } from './RoomDetailsDialog';

const SHOWS: Array<{ key: Show; label: string }> = [
  { key: 'all', label: 'All' }, { key: 'ready', label: 'Ready' }, { key: 'convert', label: 'Needs converting' },
  { key: 'missing', label: 'Something missing' }, { key: 'new', label: 'Not here yet' }, { key: 'here', label: 'Already here' },
];

// The rooms of the archive (no source) or of an uploaded zip.
export function RoomList({ source, converter, busy, version, onStarted }: {
  source: string | null;
  converter: ArchiveStatus['converter'];
  /** Something is running on the server, so nothing else can start. */
  busy: boolean;
  /** The list is read again when this changes. */
  version: string;
  onStarted: () => void;
}) {
  const toast = useToast();
  const [params, setParams] = useSearchParams();
  const show = SHOWS.find(s => s.key === params.get('show'))?.key ?? 'all';
  const folder = params.get('folder') ?? '';
  const page = Math.max(1, Number(params.get('page')) || 1);
  const [typed, setTyped] = useState(params.get('query') ?? '');
  const [query, setQuery] = useState(typed);
  const set = (patch: Record<string, string>) => setParams(p => {
    const next = new URLSearchParams(p);
    next.delete('page');
    for (const [k, v] of Object.entries(patch)) { if (v) next.set(k, v); else next.delete(k); }
    return next;
  }, { replace: true });
  // The server searches; wait until the typing pauses.
  useEffect(() => {
    if (typed === query) return;
    const id = window.setTimeout(() => { setQuery(typed); set({ query: typed }); }, 250);
    return () => window.clearTimeout(id);
  });

  const search = [sourceQuery(source), query && `q=${encodeURIComponent(query)}`, folder && `folder=${encodeURIComponent(folder)}`, show !== 'all' && `show=${show}`].filter(Boolean).join('&');
  const { data, error, stale, refresh } = useLive<RoomPage>(`/room-archive/rooms?${search}&page=${page - 1}`);
  useEffect(() => { void refresh(); }, [version, refresh]);
  const [chosen, setChosen] = useState<Map<string, Chosen>>(new Map());
  const [details, setDetails] = useState<string | null>(null);
  const [importing, setImporting] = useState<Chosen[] | null>(null);

  // "Choose all" can take a moment: what was clicked since then wins.
  const changes = useRef(0);
  const change = (edit: (m: Map<string, Chosen>) => void) => { changes.current++; setChosen(m => { const next = new Map(m); edit(next); return next; }); };
  const shown = data?.rooms ?? [];
  const usable = shown.filter(r => !r.problem);
  const allShown = usable.length > 0 && usable.every(r => chosen.has(r.id));
  const pick = (r: Pick<ListedRoom, 'id' | 'name' | 'needs' | 'hereId'>): Chosen => ({ id: r.id, name: r.name, needs: r.needs, here: !!r.hereId });
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  // The other list, or fewer rooms than before, may not have this page.
  useEffect(() => { if (data && !stale && page > pages) set({ page: String(pages) }); });

  const chooseAll = async () => {
    const at = ++changes.current;
    try {
      const all = await get<Array<Pick<ListedRoom, 'id' | 'name' | 'needs' | 'hereId'>>>(`/room-archive/rooms/all?${search}`);
      if (at === changes.current) change(m => all.forEach(r => m.set(r.id, pick(r))));
    } catch (e) { toast.push(`They weren't chosen: ${(e as Error).message}`, 'error'); }
  };

  return (
    <div className="card overflow-hidden">
      <div className="flex flex-wrap items-center gap-2 px-3 py-3 sm:px-3.5">
        <div className="relative w-full sm:w-[280px]">
          <Search className="pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-ink-400" />
          <input type="search" value={typed} onChange={e => setTyped(e.target.value)} placeholder="Name, text, tag, number or folder" aria-label="Find a room" className="input !pl-8" />
        </div>
        <FolderFilter folders={data?.folders ?? []} value={folder} onChange={f => set({ folder: f })} />
        <Segmented label="Which rooms" options={SHOWS.map(s => ({ key: s.key, label: data ? `${s.label} ${data.counts[s.key].toLocaleString()}` : s.label }))} value={show} onChange={k => set({ show: k === 'all' ? '' : k })} />
      </div>
      <div className="flex min-h-[46px] flex-wrap items-center gap-2 border-t border-ink-800 px-3 py-2 text-[13px] sm:px-3.5">
        <span className="text-ink-400">{chosen.size ? `${plural(chosen.size, 'room')} chosen` : 'Choose the rooms to import.'}</span>
        {data && data.total > 0 && <button type="button" className="btn-ghost btn-sm" disabled={stale} onClick={chooseAll}>Choose all {data.total.toLocaleString()}</button>}
        {chosen.size > 0 && <button type="button" className="btn-ghost btn-sm" onClick={() => change(m => m.clear())}>Choose none</button>}
        {!!data?.inventions && <button type="button" className="btn-secondary btn-sm sm:ml-auto" disabled={busy} onClick={() => setImporting([])}>Only the inventions…</button>}
        <button type="button" className={`btn-primary btn-sm ${data?.inventions ? '' : 'sm:ml-auto'}`} disabled={busy || chosen.size === 0} onClick={() => setImporting([...chosen.values()])}>
          Import {chosen.size ? plural(chosen.size, 'room') : ''}…
        </button>
      </div>
      {error && <LoadError what="the rooms" error={error} onRetry={refresh} className="m-3" />}
      {!data && !error && <Loading what="rooms" />}
      {data && shown.length === 0 && <Empty title="No rooms found" blurb={query || folder || show !== 'all' ? 'Try other words or another folder, or show all rooms.' : 'There is no room in here that can be imported.'} />}
      {shown.length > 0 && (
        <div className={`table-scroll ${stale ? 'opacity-60' : ''}`}>
          <table className="data min-w-[860px]">
            <thead>
              <tr>
                <th className="w-8">
                  <input type="checkbox" aria-label="Choose every room on this page" checked={allShown}
                    onChange={() => change(m => usable.forEach(r => { if (allShown) m.delete(r.id); else m.set(r.id, pick(r)); }))} />
                </th>
                <th>Room</th><th>State</th><th className="num">Sub-rooms</th><th>Last saved</th><th className="num">Size</th><th>On this server</th><th><span className="sr-only">Actions</span></th>
              </tr>
            </thead>
            <tbody>
              {shown.map(r => (
                <tr key={r.id} className="table-row-hover">
                  <td>
                    <input type="checkbox" aria-label={`Choose ${r.name}`} disabled={!!r.problem} checked={chosen.has(r.id)}
                      onChange={() => change(m => { if (!m.delete(r.id)) m.set(r.id, pick(r)); })} />
                  </td>
                  <td className="max-w-[340px]">
                    <button type="button" className="block max-w-full truncate text-left font-bold hover:underline" onClick={() => setDetails(r.id)}>{r.name}</button>
                    <span className="block truncate text-[13px] text-ink-400" title={placeOf(r)}>{clip(r.description.replace(/\s+/g, ' '), 90) || placeOf(r)}</span>
                  </td>
                  <td><NeedBadges needs={r.needs} problem={r.problem} /></td>
                  <td className="num">{r.subRooms}</td>
                  <td className="whitespace-nowrap">{shortDate(r.lastSavedAt)}{r.copies > 1 && <span className="block text-[13px] text-ink-400">{plural(r.copies, 'copy', 'copies')}</span>}</td>
                  <td className="num whitespace-nowrap">{fileSize(r.bytes)}</td>
                  <td className="whitespace-nowrap">{r.hereId ? <Link to={`/rooms/${r.hereId}`} className="hover:underline">Already here</Link> : <span className="text-ink-400">No</span>}</td>
                  <td className="num"><button type="button" className="btn-secondary btn-sm" onClick={() => setDetails(r.id)} aria-label={`Details of ${r.name}`}>Details</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {pages > 1 && (
        <div className="flex items-center justify-end gap-2 border-t border-ink-800 px-3.5 py-2.5">
          <span className="mr-2 text-[13px] text-ink-400">Page {page} of {pages}</span>
          <button type="button" className="btn-secondary btn-sm" disabled={page <= 1} onClick={() => set({ page: String(page - 1) })}>Previous</button>
          <button type="button" className="btn-secondary btn-sm" disabled={page >= pages} onClick={() => set({ page: String(page + 1) })}>Next</button>
        </div>
      )}
      {!!data?.problems.length && (
        <details className="border-t border-ink-800 px-3.5 py-2.5 text-[13px]">
          <summary className="cursor-pointer text-ink-400">{plural(data.problems.length, 'folder')} couldn't be read</summary>
          <ul className="mt-1 max-h-40 space-y-0.5 overflow-y-auto break-all text-ink-400">{data.problems.map(p => <li key={p}>{p}</li>)}</ul>
        </details>
      )}
      {details && !importing && (
        <RoomDetailsDialog id={details} source={source} onClose={() => setDetails(null)} onOpen={setDetails}
          onImport={(id, room) => setImporting([{ id, name: room.room.name, needs: room.room.needs, here: !!room.hereId }])} />
      )}
      {importing && (
        <ImportDialog rooms={importing} inventions={data?.inventions ?? 0} source={source} converter={converter} busy={busy}
          onClose={() => setImporting(null)}
          onStarted={() => { setImporting(null); setDetails(null); change(m => m.clear()); onStarted(); }} />
      )}
    </div>
  );
}

// The folders of the archive as a tree. People keep their rooms in a folder or
// zip with their name.
function FolderFilter({ folders, value, onChange }: { folders: RoomPage['folders']; value: string; onChange: (folder: string) => void }) {
  if (folders.length === 0 && !value) return null;
  return (
    <select aria-label="Folder" value={value} onChange={e => onChange(e.target.value)} className={`input w-full sm:!w-[280px] ${value ? '!bg-tint font-semibold text-tint-text' : ''}`}>
      <option value="">All folders</option>
      {value && !folders.some(f => f.path === value) && <option value={value}>{value}</option>}
      {folders.map(f => {
        const parts = f.path.split('/');
        return <option key={f.path} value={f.path}>{'\u00a0'.repeat(4 * (parts.length - 1))}{parts.at(-1)} ({f.rooms.toLocaleString()})</option>;
      })}
    </select>
  );
}
