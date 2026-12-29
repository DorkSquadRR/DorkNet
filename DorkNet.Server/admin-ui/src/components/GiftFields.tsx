import { useMemo, useState } from 'react';
import { useApi } from '../lib/useApi';
import { GIVEABLE_CURRENCIES, TOKENS } from '../lib/format';

// Avatar-item slot ids from the watch enum (RecRoom.Avatar.Data.OutfitType
// in the decompiled client).
const SLOT_NAMES: Record<number, string> = {
  0: 'Head', 1: 'Face', 2: 'Hair', 3: 'Torso',
  4: 'Legs', 5: 'Feet', 6: 'Accessory', 7: 'Hand item',
};

// GiftRarity: RecNet.Avatars+GiftRarity. The game colours the box and its
// effects by it.
const RARITIES = [
  { value: 0, label: 'Common' },
  { value: 10, label: 'Uncommon' },
  { value: 20, label: 'Rare' },
  { value: 30, label: 'Epic' },
  { value: 50, label: 'Legendary' },
];

interface AvatarItem {
  // The exact RecNet desc to gift: a bare base GUID (default colour) or a
  // "{guid},{swatch},{mask}," string for a colour variant.
  desc: string;
  guid: string;
  slot: number;
  friendlyName: string;
  color: string | null;
  isVariant: boolean;
}

export interface GiftDraft {
  item: AvatarItem | null;
  itemId: string;
  itemType: 0 | 1;
  currency: number;
  amount: string;
  xp: string;
  message: string;
  rarity: number;
}
export const EMPTY_GIFT: GiftDraft = {
  item: null, itemId: '', itemType: 0, currency: TOKENS, amount: '', xp: '', message: 'A gift from the admins.', rarity: 0,
};

const whole = (s: string) => (s.trim() === '' ? 0 : Number(s));

export function giftProblem(g: GiftDraft): string | null {
  for (const [value, name] of [[g.amount, 'amount'], [g.xp, 'XP']] as const)
    if (!Number.isInteger(whole(value)) || whole(value) < 0) return `Enter a whole number for the ${name}.`;
  return g.item || g.itemId.trim() || whole(g.amount) || whole(g.xp) ? null : 'Choose an item, or an amount to give.';
}

export function giftBody(g: GiftDraft) {
  const item = g.itemId.trim() || g.item?.desc || null;
  return {
    AvatarItemGuid: item,
    AvatarItemType: item ? g.itemType : null,
    CurrencyType: whole(g.amount) ? g.currency : null,
    Currency: whole(g.amount) || null,
    Xp: whole(g.xp) || null,
    Message: g.message.trim() || null,
    Rarity: g.rarity,
  };
}

// What goes in the gift box a player opens in the game.
export function GiftFields({ value, onChange }: { value: GiftDraft; onChange: (g: GiftDraft) => void }) {
  const set = (patch: Partial<GiftDraft>) => onChange({ ...value, ...patch });
  return (
    <div className="space-y-4">
      <ItemPicker selected={value.item} onSelect={item => set({ item, itemId: '', itemType: 0 })} />
      <div className="grid gap-3 sm:grid-cols-3">
        <label className="block">
          <span className="label mb-1 block">Currency</span>
          <select value={value.currency} onChange={e => set({ currency: Number(e.target.value) })} className="input">
            {GIVEABLE_CURRENCIES.map(c => <option key={c.value} value={c.value}>{c.label}</option>)}
          </select>
        </label>
        <label className="block">
          <span className="label mb-1 block">Amount</span>
          <input inputMode="numeric" value={value.amount} onChange={e => set({ amount: e.target.value })} placeholder="None" className="input" />
        </label>
        <label className="block">
          <span className="label mb-1 block">XP</span>
          <input inputMode="numeric" value={value.xp} onChange={e => set({ xp: e.target.value })} placeholder="None" className="input" />
        </label>
      </div>
      <div className="grid gap-3 sm:grid-cols-[1fr_160px]">
        <label className="block">
          <span className="label mb-1 block">Message on the card</span>
          <input value={value.message} onChange={e => set({ message: e.target.value })} className="input" />
        </label>
        <label className="block">
          <span className="label mb-1 block">Box</span>
          <select value={value.rarity} onChange={e => set({ rarity: Number(e.target.value) })} className="input">
            {RARITIES.map(r => <option key={r.value} value={r.value}>{r.label}</option>)}
          </select>
        </label>
      </div>
      <details>
        <summary className="link w-fit cursor-pointer">Give an item by its id</summary>
        <div className="mt-2 grid gap-3 sm:grid-cols-[1fr_160px]">
          <label className="block">
            <span className="label mb-1 block">Item id</span>
            <input value={value.itemId} onChange={e => set({ itemId: e.target.value, item: null })} placeholder="00000000-0000-0000-0000-000000000000" className="input font-mono text-xs" />
          </label>
          <label className="block">
            <span className="label mb-1 block">Kind</span>
            <select value={value.itemType} onChange={e => set({ itemType: Number(e.target.value) as 0 | 1 })} className="input">
              <option value={0}>Outfit item</option>
              <option value={1}>Hair dye</option>
            </select>
          </label>
        </div>
      </details>
    </div>
  );
}

function ItemPicker({ selected, onSelect }: { selected: AvatarItem | null; onSelect: (i: AvatarItem | null) => void }) {
  const { data: catalog, error, refresh } = useApi<AvatarItem[]>('/avatar-items', { timeoutMs: 60_000 });
  const [search, setSearch] = useState('');
  const [slot, setSlot] = useState<number | 'all'>('all');
  const slots = useMemo(() => [...new Set((catalog ?? []).map(c => c.slot))].sort((a, b) => a - b), [catalog]);
  const found = useMemo(() => {
    const term = search.trim().toLowerCase();
    return (catalog ?? []).filter(it => (slot === 'all' || it.slot === slot)
      && (!term || [it.friendlyName, it.color ?? '', it.guid].some(s => s.toLowerCase().includes(term))));
  }, [catalog, search, slot]);

  if (selected) {
    return (
      <div className="flex items-center justify-between gap-3 rounded-md bg-tint px-3 py-2">
        <span><b className="text-tint-text">{selected.friendlyName || 'Unnamed item'}</b>{selected.color && `, ${selected.color}`} <span className="text-[13px] text-ink-400">{SLOT_NAMES[selected.slot]}</span></span>
        <button type="button" onClick={() => onSelect(null)} className="btn-secondary btn-sm">Change</button>
      </div>
    );
  }
  return (
    <div>
      <div className="mb-2 flex gap-2">
        <input value={search} onChange={e => setSearch(e.target.value)} placeholder="Find an item by name or colour" aria-label="Find an item" className="input flex-1" />
        <select value={slot} onChange={e => setSlot(e.target.value === 'all' ? 'all' : Number(e.target.value))} aria-label="Worn on" className="input w-36">
          <option value="all">Worn anywhere</option>
          {slots.map(s => <option key={s} value={s}>{SLOT_NAMES[s] ?? `Slot ${s}`}</option>)}
        </select>
      </div>
      <div className="h-44 overflow-y-auto rounded-md border border-ink-800">
        {error && <div className="p-3 text-[13px] text-danger">Couldn't load the items: {error} <button type="button" className="link" onClick={refresh}>Try again</button></div>}
        {!catalog && !error && <div className="p-3 text-[13px] text-ink-400">Loading items…</div>}
        {catalog && found.length === 0 && <div className="p-3 text-[13px] text-ink-400">No item matches.</div>}
        {found.slice(0, 200).map(it => (
          <button
            key={it.desc}
            type="button"
            onClick={() => onSelect(it)}
            className="flex w-full items-center justify-between gap-3 border-b border-ink-800 px-3 py-1.5 text-left last:border-0 hover:bg-ink-850 focus-visible:-outline-offset-2"
          >
            <span>{it.friendlyName || 'Unnamed item'}{it.color && <span className="text-ink-400">, {it.color}</span>}</span>
            <span className="shrink-0 text-[13px] text-ink-400">{SLOT_NAMES[it.slot] ?? `Slot ${it.slot}`}</span>
          </button>
        ))}
        {found.length > 200 && <div className="p-3 text-[13px] text-ink-400">{(found.length - 200).toLocaleString()} more. Type part of a name to narrow it down.</div>}
      </div>
    </div>
  );
}
