import { useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { useSearchParams } from 'react-router';
import { api, get } from '../lib/api';
import { num } from '../lib/format';
import { plural } from '../lib/ops';
import { groupStore, hasEnded, kindName, matches, money, priceText, shared, type StoreCatalogue, type StoreGroup, type StorePatch, type StoreRow } from '../lib/store';
import type { StorefrontDefinition } from '../lib/types';
import { useLive } from '../lib/useLive';
import { Confirm } from '../components/Confirm';
import { Empty } from '../components/Empty';
import { Search, X } from '../components/Icons';
import { Modal } from '../components/Modal';
import { PageHeader } from '../components/PageHeader';
import { Loading, LoadError } from '../components/Panel';
import { PriceFields, readPrice } from '../components/store/PriceFields';
import { StoreEditor } from '../components/store/StoreEditor';
import { Switch } from '../components/Switch';
import { useToast } from '../components/Toast';

const VIEWS: Array<{ key: string; label: string; empty: string; has: (g: StoreGroup) => boolean }> = [
  { key: 'sale', label: 'On sale', empty: 'Nothing is on sale', has: g => g.inGame && g.onSale > 0 },
  { key: 'hidden', label: 'Hidden', empty: 'Nothing is hidden', has: g => g.inGame && g.rows.some(r => !r.isActive) },
  { key: 'ends', label: 'With an end date', empty: 'Nothing has an end date', has: g => g.inGame && g.rows.some(r => r.availableUntil) },
  { key: 'all', label: 'Everything', empty: 'The store is empty', has: g => g.inGame },
  { key: 'unknown', label: 'Never shown', empty: 'The game can show every item here', has: g => !g.inGame },
];
const SORTS: Array<{ key: string; label: string; by: (a: StoreGroup, b: StoreGroup) => number }> = [
  { key: 'bought', label: 'Most bought first', by: (a, b) => b.bought - a.bought },
  { key: 'name', label: 'Name, A to Z', by: () => 0 },
  { key: 'dear', label: 'Most expensive first', by: (a, b) => Math.max(...b.rows.map(r => r.price)) - Math.max(...a.rows.map(r => r.price)) },
  { key: 'cheap', label: 'Cheapest first', by: (a, b) => Math.min(...a.rows.map(r => r.price)) - Math.min(...b.rows.map(r => r.price)) },
  { key: 'changed', label: 'Last changed first', by: (a, b) => b.changedAt - a.changedAt },
];
const PAGE = 50;

const WIDE = '(min-width: 1280px)';
const useWide = () => useSyncExternalStore(
  fn => { const m = window.matchMedia(WIDE); m.addEventListener('change', fn); return () => m.removeEventListener('change', fn); },
  () => window.matchMedia(WIDE).matches);

export function Store() {
  const [catalogue, setCatalogue] = useState<StoreCatalogue | null>(null);
  const [error, setError] = useState<string | null>(null);
  const load = () => { get<StoreCatalogue>('/store').then(c => { setCatalogue(c); setError(null); }).catch(e => setError((e as Error).message)); };
  useEffect(load, []);
  const { data: shelfData } = useLive<StorefrontDefinition[]>('/storefronts');
  const shelves = shelfData ?? [];
  const shelfName = (key: string) => shelves.find(s => s.key === key)?.displayName ?? key;

  // What the list shows lives in the address, like on Players.
  const [params, setParams] = useSearchParams();
  const view = VIEWS.find(v => v.key === params.get('view')) ?? VIEWS[0];
  const sort = SORTS.find(s => s.key === params.get('sort')) ?? SORTS[0];
  const kind = params.get('kind') ?? '';
  const shelf = params.get('shelf') ?? '';
  const query = params.get('query') ?? '';
  const [limit, setLimit] = useState(PAGE);
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const set = (patch: Record<string, string>) => {
    setLimit(PAGE);
    setParams(now => {
      const next = new URLSearchParams(now);
      for (const [k, v] of Object.entries(patch)) if (v) next.set(k, v); else next.delete(k);
      return next;
    }, { replace: true });
  };

  const groups = useMemo(() => groupStore(catalogue?.items ?? []).sort((a, b) => a.name.localeCompare(b.name)), [catalogue]);
  // Every filter but the view, so the counts say what a view would show.
  const matching = useMemo(() => {
    return groups.filter(g => (!kind || g.kind === kind) && (!shelf || g.rows.some(r => r.storefront === shelf)) && matches(g, query).length > 0);
  }, [groups, query, kind, shelf]);
  const found = useMemo(() => matching.filter(view.has).sort(sort.by), [matching, view, sort]);
  const kinds = useMemo(() => [...new Set(groups.map(g => g.kind))].sort((a, b) => kindName(a).localeCompare(kindName(b))), [groups]);
  const usedShelves = useMemo(() => [...new Set(groups.flatMap(g => g.rows.map(r => r.storefront)))].filter(k => k !== 'main' && k !== 'watch'), [groups]);
  const filtered = !!(query || kind || shelf);

  const toast = useToast();
  const change = async (rows: StoreRow[], patch: StorePatch, name: string) => {
    const ids = rows.map(r => r.id);
    await api('/store/change', { method: 'POST', timeoutMs: 60_000, body: { Ids: ids, Name: name, ...patch } });
    const { noEnd, ...values } = patch;
    const hit = new Set(ids), at = new Date().toISOString();
    setCatalogue(c => c && { ...c, items: c.items.map(i => hit.has(i.id) ? { ...i, ...values, ...(noEnd ? { availableUntil: null } : {}), updatedAt: at } : i) });
  };
  const quick = async (g: StoreGroup, patch: StorePatch, done: string) => {
    try { await change(g.rows, patch, g.name); toast.push(done, 'success'); } catch (e) { toast.push((e as Error).message, 'error'); }
  };

  // The open item. Leaving one with unsaved changes asks first.
  const wide = useWide();
  const [openKey, setOpenKey] = useState<string | null>(null);
  const [leaving, setLeaving] = useState<{ to: string | null } | null>(null);
  const dirty = useRef(false);
  const open = groups.find(g => g.key === openKey) ?? null;
  const go = (to: string | null) => { if (dirty.current && to !== openKey) setLeaving({ to }); else setOpenKey(to); };
  const editor = open && (
    <StoreEditor
      key={open.key}
      group={open}
      shelves={shelves}
      salesDays={catalogue!.salesDays}
      onChange={change}
      onRenamed={(row, displayName, description) => setCatalogue(c => c && { ...c, items: c.items.map(i => i.id === row.id ? { ...i, displayName, description } : i) })}
      onDeleted={row => { dirty.current = false; setOpenKey(null); setCatalogue(c => c && { ...c, items: c.items.filter(i => i.id !== row.id) }); }}
      onDirty={d => { dirty.current = d; }}
    />
  );

  const picked = groups.filter(g => chosen.has(g.key));
  const pickedRows = picked.flatMap(g => g.rows);
  const allChosen = found.length > 0 && found.every(g => chosen.has(g.key));
  const toggle = (key: string) => setChosen(now => { const next = new Set(now); if (!next.delete(key)) next.add(key); return next; });
  const [bulk, setBulk] = useState<'show' | 'hide' | 'price' | 'shelf' | null>(null);
  const bulkName = picked.length === 1 ? picked[0].name : plural(picked.length, 'item');
  // Bulk dialogs show what went wrong and stay open.
  const runBulk = async (patch: StorePatch, done: string) => {
    await change(pickedRows, patch, bulkName);
    toast.push(done, 'success');
    setChosen(new Set());
    setBulk(null);
  };
  const withColours = pickedRows.length > picked.length ? `, ${num(pickedRows.length)} with their colours` : '';

  return (
    <div>
      <PageHeader
        title="Store"
        note={catalogue && `${plural(groups.filter(g => g.inGame && g.onSale > 0).length, 'item')} on sale. ${plural(catalogue.items.reduce((n, i) => n + i.bought, 0), 'purchase')} in the last ${catalogue.salesDays} days.`}
      />
      {error && <LoadError what="the store" error={error} onRetry={load} className="mb-3.5" />}
      {!catalogue && !error && <div className="card"><Loading what="the store" /></div>}
      {catalogue && (
        <div className={open && wide ? 'grid grid-cols-[minmax(0,1fr)_380px] items-start gap-3.5' : ''}>
          <div className="card overflow-hidden">
            <div role="group" aria-label="Which items" className="flex gap-1 overflow-x-auto border-b border-ink-800 px-2 pt-2 sm:px-3.5">
              {VIEWS.map(v => (
                <button
                  key={v.key}
                  type="button"
                  aria-current={v.key === view.key ? 'true' : undefined}
                  onClick={() => set({ view: v.key === VIEWS[0].key ? '' : v.key })}
                  className={`whitespace-nowrap px-3 pb-2.5 pt-2 focus-visible:-outline-offset-2 ${v.key === view.key ? 'font-bold shadow-[inset_0_-3px_rgb(var(--brand-300))]' : 'font-medium text-ink-400 hover:text-ink-50'}`}
                >
                  {v.label} <span className="text-[13px] font-normal text-ink-400">{num(matching.filter(v.has).length)}</span>
                </button>
              ))}
            </div>
            <div className="flex flex-wrap items-center gap-2 px-3 py-3 sm:px-3.5">
              <div className="relative w-full sm:w-[260px]">
                <Search className="pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-ink-400" />
                <input type="search" value={query} onChange={e => set({ query: e.target.value })} placeholder="Item or colour" aria-label="Find an item" className="input !pl-8" />
              </div>
              <select value={kind} onChange={e => set({ kind: e.target.value })} aria-label="Kind" className="input min-w-0 flex-1 sm:!w-44 sm:flex-none">
                <option value="">Every kind</option>
                {kinds.map(k => <option key={k} value={k}>{kindName(k)}</option>)}
              </select>
              {(usedShelves.length > 0 || shelf) && (
                <select value={shelf} onChange={e => set({ shelf: e.target.value })} aria-label="Room shop" className="input min-w-0 flex-1 sm:!w-44 sm:flex-none">
                  <option value="">Every shop</option>
                  {usedShelves.map(k => <option key={k} value={k}>{shelfName(k)}</option>)}
                </select>
              )}
              <select value={sort.key} onChange={e => set({ sort: e.target.value === SORTS[0].key ? '' : e.target.value })} aria-label="Order" className="input min-w-0 flex-1 sm:!w-48 sm:flex-none">
                {SORTS.map(s => <option key={s.key} value={s.key}>{s.label}</option>)}
              </select>
              {filtered && <button type="button" className="link" onClick={() => set({ query: '', kind: '', shelf: '' })}>Clear filters</button>}
            </div>
            {picked.length > 0 && (
              <div role="region" aria-label="Chosen items" className="flex flex-wrap items-center gap-2 bg-[rgb(var(--bulk))] px-3.5 py-2.5 text-white">
                <b className="mr-1">{plural(picked.length, 'item')} chosen{withColours}</b>
                {!allChosen && <button type="button" onClick={() => setChosen(new Set(found.map(g => g.key)))} className="btn-secondary btn-sm">Choose all {num(found.length)}</button>}
                <button type="button" onClick={() => setBulk('price')} className="btn-secondary btn-sm">Set price…</button>
                <button type="button" onClick={() => setBulk('shelf')} className="btn-secondary btn-sm">Where it's sold…</button>
                <button type="button" onClick={() => setBulk('show')} className="btn-secondary btn-sm">Put on sale…</button>
                <button type="button" onClick={() => setBulk('hide')} className="btn-warn btn-sm">Hide…</button>
                <button type="button" onClick={() => setChosen(new Set())} className="ml-auto px-2 text-[13px] font-semibold text-white underline">Clear</button>
              </div>
            )}
            {view.key === 'unknown' && found.length > 0 && <p className="border-t border-ink-800 px-4 py-2.5 text-[13px] text-ink-400 sm:px-[18px]">The game's shop can't show these, so players never see them.</p>}
            {found.length === 0
              ? <Empty title={filtered ? 'No items found' : view.empty} />
              : (
                <div className="table-scroll">
                  <table className="data">
                    <thead>
                      <tr>
                        <th className="w-10"><input type="checkbox" checked={allChosen} onChange={() => setChosen(allChosen ? new Set() : new Set(found.map(g => g.key)))} aria-label="Choose every item found" /></th>
                        <th>Item</th>
                        <th className="hidden sm:table-cell">Kind</th>
                        <th>Price</th>
                        <th className="num hidden md:table-cell" title={`In the last ${catalogue.salesDays} days`}>Bought</th>
                        <th className="num">On sale</th>
                      </tr>
                    </thead>
                    <tbody>
                      {found.slice(0, limit).map(g => (
                        <tr key={g.key} className={chosen.has(g.key) || g.key === openKey ? 'bg-sel' : 'table-row-hover'}>
                          <td><input type="checkbox" checked={chosen.has(g.key)} onChange={() => toggle(g.key)} aria-label={`Choose ${g.name}`} /></td>
                          <td>
                            <button type="button" onClick={() => go(g.key)} aria-expanded={g.key === openKey} className="text-left font-bold hover:underline">{g.name}</button>
                            <Detail group={g} query={query} shelfName={shelfName} />
                          </td>
                          <td className="hidden whitespace-nowrap sm:table-cell">{kindName(g.kind)}</td>
                          <td className="whitespace-nowrap"><PriceCell group={g} onSave={price => quick(g, { price }, `${g.name} now costs ${money(price, g.rows[0].currencyType)}.`)} onOpen={() => go(g.key)} /></td>
                          <td className="num hidden md:table-cell">{g.bought ? num(g.bought) : <span className="text-ink-400">0</span>}</td>
                          <td className="num">
                            <Switch label={`Sell ${g.name}`} checked={g.rows.some(r => r.isActive)} onChange={isActive => quick(g, { isActive }, isActive ? `${g.name} is on sale.` : `${g.name} is hidden.`)} />
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            {found.length > limit && (
              <div className="flex items-center justify-between gap-3 border-t border-ink-800 px-4 py-3 text-[13px] text-ink-400 sm:px-[18px]">
                1 to {num(limit)} of {num(found.length)}
                <button type="button" className="btn-secondary btn-sm" onClick={() => setLimit(l => l + PAGE)}>Show {num(Math.min(PAGE, found.length - limit))} more</button>
              </div>
            )}
          </div>
          {open && wide && (
            <aside aria-label={open.name} className="card sticky top-[72px] flex max-h-[calc(100vh-88px)] flex-col">
              <div className="flex items-start justify-between gap-3 border-b border-ink-800 px-4 py-3">
                <h2 className="text-base">{open.name}</h2>
                <button type="button" onClick={() => go(null)} className="-mr-1.5 rounded-md p-1.5 text-ink-400 hover:bg-ink-850 hover:text-ink-50" aria-label="Close"><X className="size-[18px]" /></button>
              </div>
              <div className="overflow-y-auto px-4 py-4">{editor}</div>
            </aside>
          )}
        </div>
      )}
      {open && !wide && <Modal title={open.name} open onClose={() => go(null)} size="lg">{editor}</Modal>}
      <Confirm
        open={!!leaving}
        onClose={() => setLeaving(null)}
        title="Leave without saving"
        body={`Your changes to ${open?.name ?? 'this item'} are not saved yet.`}
        confirmLabel="Leave without saving"
        destructive
        onConfirm={() => { dirty.current = false; setOpenKey(leaving!.to); }}
      />
      {bulk && <BulkDialog
        kind={bulk}
        name={bulkName + withColours}
        rows={pickedRows}
        shelves={shelves}
        onClose={() => setBulk(null)}
        onRun={runBulk}
      />}
    </div>
  );
}

// The line under a name: its colours, where else it is sold, when it ends.
function Detail({ group: g, query, shelfName }: { group: StoreGroup; query: string; shelfName: (key: string) => string }) {
  const parts: string[] = [];
  if (g.rows.length > 1) {
    const hit = query.trim() ? matches(g, query).length : 0;
    const active = g.rows.filter(r => r.isActive).length;
    parts.push(hit && hit < g.rows.length ? `${hit} of ${g.rows.length} ${hit === 1 ? 'colours matches' : 'colours match'}` : active > 0 && active < g.rows.length ? `${active} of ${g.rows.length} colours on sale` : `${g.rows.length} colours`);
  }
  const place = shared(g.rows, r => r.storefront);
  if (place && place !== 'main' && place !== 'watch') parts.push(`also in ${shelfName(place)}`);
  const ends = g.rows.map(r => r.availableUntil).filter((d): d is string => !!d).sort()[0];
  if (ends) parts.push(`${g.rows.some(hasEnded) ? 'ended' : 'until'} ${new Date(ends).toLocaleDateString(undefined, { day: 'numeric', month: 'short' })}`);
  if (parts.length === 0) return null;
  const text = parts.join(', ');
  return <div className="text-[13px] text-ink-400">{text.charAt(0).toUpperCase() + text.slice(1)}</div>;
}

// A price you can click and type over. Enter or leaving the field saves.
function PriceCell({ group, onSave, onOpen }: { group: StoreGroup; onSave: (price: number) => void; onOpen: () => void }) {
  const [text, setText] = useState<string | null>(null);
  const button = useRef<HTMLButtonElement>(null);
  const price = shared(group.rows, r => r.price);
  const sameCurrency = shared(group.rows, r => r.currencyType) !== null;
  const finish = (save: boolean) => {
    const next = text === null ? null : readPrice(text);
    if (save && next !== null && next !== price) onSave(next);
    setText(null);
  };
  if (text === null) {
    return <button ref={button} type="button" onClick={() => sameCurrency && price !== null ? setText(String(price)) : onOpen()} aria-label={`Price of ${group.name}, ${priceText(group.rows)}`} className="-mx-2 rounded-md border border-transparent px-2 py-1 text-left hover:border-ink-700 hover:bg-ink-950">{priceText(group.rows)}</button>;
  }
  return (
    <input
      autoFocus
      inputMode="numeric"
      aria-label={`New price of ${group.name}`}
      aria-invalid={readPrice(text) === null}
      value={text}
      onFocus={e => e.target.select()}
      onChange={e => setText(e.target.value)}
      onBlur={() => finish(true)}
      onKeyDown={e => { if (e.key === 'Enter') finish(true); if (e.key === 'Escape') finish(false); }}
      className="input -mx-2 !h-[30px] !w-28 !px-2"
    />
  );
}

function BulkDialog({ kind, name, rows, shelves, onClose, onRun }: {
  kind: 'show' | 'hide' | 'price' | 'shelf';
  name: string;
  rows: StoreRow[];
  shelves: StorefrontDefinition[];
  onClose: () => void;
  onRun: (patch: StorePatch, done: string) => Promise<void>;
}) {
  const [price, setPrice] = useState(shared(rows, r => r.price)?.toString() ?? '');
  const [currency, setCurrency] = useState(shared(rows, r => r.currencyType) ?? 2);
  const [shelf, setShelf] = useState('main');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const amount = readPrice(price);
  const job = {
    show: { title: 'Put on sale', button: 'Put on sale', patch: { isActive: true }, done: `${name}: on sale.` },
    hide: { title: 'Hide from the store', button: 'Hide', patch: { isActive: false }, done: `${name}: hidden.` },
    price: { title: 'Set the price', button: 'Set price', patch: { price: amount ?? 0, currencyType: currency }, done: `${name}: now ${money(amount ?? 0, currency)}.` },
    shelf: { title: "Where it's sold", button: 'Save', patch: { storefront: shelf }, done: `${name}: moved.` },
  }[kind];
  const run = async () => {
    setBusy(true);
    setError(null);
    try { await onRun(job.patch, job.done); } catch (e) { setError((e as Error).message); setBusy(false); }
  };
  return (
    <Modal
      open
      title={job.title}
      onClose={onClose}
      busy={busy}
      footer={<>
        <button type="button" className="btn-secondary" onClick={onClose} disabled={busy}>Cancel</button>
        <button type="button" className={kind === 'hide' ? 'btn-danger' : 'btn-primary'} onClick={run} disabled={busy || (kind === 'price' && amount === null)}>{busy ? 'Working…' : job.button}</button>
      </>}
    >
      <div className="space-y-3">
        <p><b>{name}</b></p>
        {kind === 'price' && <PriceFields price={price} currency={currency} onPrice={setPrice} onCurrency={setCurrency} mixed={shared(rows, r => r.price) === null} autoFocus />}
        {kind === 'shelf' && (
          <select className="input" value={shelf} onChange={e => setShelf(e.target.value)} aria-label="Where it's sold" data-autofocus>
            <option value="main">The watch shop</option>
            {shelves.filter(s => s.key !== 'main' && s.key !== 'watch').map(s => <option key={s.key} value={s.key}>The watch shop and {s.displayName}</option>)}
          </select>
        )}
        <p className="text-ink-400">{kind === 'hide' ? "Players can't buy them until you put them back. Players who own them keep them." : 'Players see it the next time their shop loads.'}</p>
        {error && <p role="alert" className="rounded-md bg-[rgb(var(--danger-tint))] px-3 py-2 text-[13.5px] text-danger">{error}</p>}
      </div>
    </Modal>
  );
}
