import { useEffect, useState } from 'react';
import { api } from '../../lib/api';
import { relativeTime } from '../../lib/format';
import { plural } from '../../lib/ops';
import { colorName, hasEnded, money, shared, type StoreGroup, type StorePatch, type StoreRow } from '../../lib/store';
import type { StorefrontDefinition } from '../../lib/types';
import { Confirm } from '../Confirm';
import { Switch } from '../Switch';
import { useToast } from '../Toast';
import { PriceFields, readPrice } from './PriceFields';

const local = (iso: string | null) => {
  if (!iso) return '';
  const d = new Date(iso);
  return new Date(d.getTime() - d.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
};
const MIXED = 'mixed';

// Everything about one item. An item with colours is edited as a whole, or
// one colour at a time.
export function StoreEditor({ group, shelves, salesDays, onChange, onRenamed, onDeleted, onDirty }: {
  group: StoreGroup;
  shelves: StorefrontDefinition[];
  salesDays: number;
  onChange: (rows: StoreRow[], patch: StorePatch, name: string) => Promise<void>;
  onRenamed: (row: StoreRow, displayName: string, description: string) => void;
  onDeleted: (row: StoreRow) => void;
  onDirty: (dirty: boolean) => void;
}) {
  const [only, setOnly] = useState<number | null>(null);
  const rows = only === null ? group.rows : group.rows.filter(r => r.id === only);
  const many = group.rows.length > 1;
  const one = rows.length === 1 ? rows[0] : null;
  const title = one && many ? `${group.name}, ${colorName(one)}` : group.name;

  const was = {
    price: shared(rows, r => r.price)?.toString() ?? '',
    currency: shared(rows, r => r.currencyType) ?? rows[0].currencyType,
    shelf: shared(rows, r => r.storefront) ?? MIXED,
    until: shared(rows, r => r.availableUntil) === null && rows.some(r => r.availableUntil) ? MIXED : local(rows[0].availableUntil),
    name: one?.displayName ?? '',
    description: one?.description ?? '',
  };
  const [draft, setDraft] = useState(was);
  const [busy, setBusy] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const toast = useToast();
  // Start over when what is being edited changes under the form.
  const stamp = JSON.stringify([only, was]);
  useEffect(() => { setDraft(was); }, [stamp]); // eslint-disable-line react-hooks/exhaustive-deps

  const dirty = JSON.stringify(draft) !== JSON.stringify(was);
  useEffect(() => { onDirty(dirty); return () => onDirty(false); }, [dirty]); // eslint-disable-line react-hooks/exhaustive-deps

  const price = readPrice(draft.price);
  const problem = draft.price !== was.price && price === null ? 'A price is a whole number, up to 10,000,000.'
    : one && !draft.name.trim() ? 'An item needs a name.' : null;

  const save = async () => {
    setBusy(true);
    try {
      const patch: StorePatch = {};
      if (draft.price !== was.price && price !== null) patch.price = price;
      if (draft.currency !== was.currency) patch.currencyType = draft.currency;
      if (draft.shelf !== was.shelf) patch.storefront = draft.shelf;
      if (draft.until !== was.until) { if (draft.until) patch.availableUntil = new Date(draft.until).toISOString(); else patch.noEnd = true; }
      if (one && (draft.name !== was.name || draft.description !== was.description)) {
        await api(`/storeitems/${one.id}`, { method: 'PUT', body: { DisplayName: draft.name.trim(), Description: draft.description.trim() } });
        onRenamed(one, draft.name.trim(), draft.description.trim());
      }
      if (Object.keys(patch).length) await onChange(rows, patch, title);
      toast.push(`${title} is saved.`, 'success');
    } catch (e) {
      toast.push((e as Error).message, 'error');
    } finally {
      setBusy(false);
    }
  };
  const flip = async (target: StoreRow[], isActive: boolean, name: string) => {
    try { await onChange(target, { isActive }, name); } catch (e) { toast.push((e as Error).message, 'error'); }
  };

  const active = rows.filter(r => r.isActive).length;
  const ended = rows.filter(r => r.isActive && hasEnded(r)).length;
  const bought = rows.reduce((n, r) => n + r.bought, 0);
  const rooms = shelves.filter(s => s.key !== 'main' && s.key !== 'watch');

  return (
    <div className="space-y-4">
      {!group.inGame && (
        <p className="rounded-md bg-[rgb(var(--warn-tint))] px-3 py-2 text-[13.5px]"><b className="text-warn">Players never see this.</b> The game's shop can't show it.</p>
      )}
      {many && (
        <label className="block">
          <span className="label mb-1 block">Change</span>
          <select className="input" value={only ?? ''} disabled={dirty} onChange={e => setOnly(e.target.value ? Number(e.target.value) : null)}>
            <option value="">All {group.rows.length} colours together</option>
            {group.rows.map(r => <option key={r.id} value={r.id}>Only {colorName(r)}</option>)}
          </select>
          {dirty && <span className="mt-1 block text-[13px] text-ink-400">Save or undo your changes before you switch.</span>}
        </label>
      )}
      <div className="flex items-center justify-between gap-3">
        <div>
          <b>On sale</b>
          <div className="text-[13px] text-ink-400">
            {ended > 0 ? (ended === rows.length ? 'The sale is over. Move the end date to sell it again.' : `The sale of ${ended} of them is over.`)
              : active === rows.length ? 'Players can buy it.' : active === 0 ? "Hidden. Players who own it keep it." : `${active} of ${rows.length} colours are on sale.`}
          </div>
        </div>
        <Switch label={`Sell ${title}`} checked={active > 0} onChange={next => flip(rows, next, title)} />
      </div>
      <div>
        <span className="label mb-1 block">Price</span>
        <PriceFields price={draft.price} currency={draft.currency} mixed={was.price === ''} onPrice={p => setDraft({ ...draft, price: p })} onCurrency={c => setDraft({ ...draft, currency: c })} />
      </div>
      <label className="block">
        <span className="label mb-1 block">Where it's sold</span>
        <select className="input" value={draft.shelf === 'watch' ? 'main' : draft.shelf} onChange={e => setDraft({ ...draft, shelf: e.target.value })}>
          {draft.shelf === MIXED && <option value={MIXED} disabled>Different places</option>}
          <option value="main">The watch shop</option>
          {rooms.map(s => <option key={s.key} value={s.key}>The watch shop and {s.scope === 'shared' ? s.displayName.toLowerCase().replace('rro', 'RRO').replace('rec center', 'Rec Center') : s.displayName}</option>)}
        </select>
        <span className="mt-1 block text-[13px] text-ink-400">A room shop with nothing of its own sells everything.</span>
      </label>
      <div>
        <label className="block">
          <span className="label mb-1 block">On sale until</span>
          <input type="datetime-local" className="input" value={draft.until === MIXED ? '' : draft.until} onChange={e => setDraft({ ...draft, until: e.target.value })} />
        </label>
        {draft.until
          ? <button type="button" className="link mt-1" onClick={() => setDraft({ ...draft, until: '' })}>{draft.until === MIXED ? 'The end dates differ. Remove them all' : 'Remove the end date'}</button>
          : <span className="mt-1 block text-[13px] text-ink-400">No end date.</span>}
      </div>
      {one && (
        <>
          <label className="block"><span className="label mb-1 block">Name in the game</span><input className="input" value={draft.name} onChange={e => setDraft({ ...draft, name: e.target.value })} /></label>
          <label className="block"><span className="label mb-1 block">Description</span><textarea rows={2} className="input" value={draft.description} onChange={e => setDraft({ ...draft, description: e.target.value })} /></label>
        </>
      )}
      {problem && <p role="alert" className="text-[13.5px] text-danger">{problem}</p>}
      <div className="flex flex-wrap items-center gap-2">
        <button type="button" className="btn-primary" disabled={!dirty || busy || !!problem} onClick={save}>{busy ? 'Saving…' : rows.length > 1 ? `Save for ${rows.length} colours` : 'Save'}</button>
        {dirty && <button type="button" className="btn-secondary" disabled={busy} onClick={() => setDraft(was)}>Undo</button>}
        {one && !one.builtIn && <button type="button" className="btn-warn ml-auto" onClick={() => setDeleting(true)}>Delete…</button>}
      </div>
      {many && only === null && (
        <div className="border-t border-ink-800 pt-3">
          <h3 className="mb-1">Colours</h3>
          <ul>
            {group.rows.map(r => (
              <li key={r.id} className="flex items-center gap-3 border-b border-ink-800 py-1.5 last:border-0">
                <button type="button" className="min-w-0 flex-1 truncate text-left font-medium hover:underline disabled:no-underline" disabled={dirty} onClick={() => setOnly(r.id)}>{colorName(r)}</button>
                <span className="text-[13px] text-ink-400">{money(r.price, r.currencyType)}</span>
                <Switch label={`Sell ${colorName(r)}`} checked={r.isActive} onChange={next => flip([r], next, `${group.name}, ${colorName(r)}`)} />
              </li>
            ))}
          </ul>
        </div>
      )}
      <p className="border-t border-ink-800 pt-3 text-[13px] text-ink-400">
        {bought ? `Bought ${plural(bought, 'time')}` : 'Not bought'} in the last {salesDays} days. Changed {relativeTime(new Date(Math.max(...rows.map(r => Date.parse(r.updatedAt)))).toISOString())}.
      </p>
      <Confirm
        open={deleting}
        onClose={() => setDeleting(false)}
        title={`Delete ${title}`}
        body="It is gone from the store for good. Players who own it keep it."
        confirmLabel="Delete item"
        destructive
        onConfirm={async () => {
          try {
            await api(`/storeitems/${one!.id}`, { method: 'DELETE' });
            toast.push(`${title} is deleted.`, 'success');
            onDeleted(one!);
          } catch (e) { toast.push((e as Error).message, 'error'); }
        }}
      />
    </div>
  );
}
