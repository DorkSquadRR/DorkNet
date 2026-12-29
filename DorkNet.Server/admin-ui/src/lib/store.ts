import { currencyName, num } from './format';

export interface StoreRow {
  id: number;
  displayName: string;
  description: string;
  category: string;
  currencyType: number;
  price: number;
  isActive: boolean;
  storefront: string;
  availableUntil: string | null;
  updatedAt: string;
  group: string;
  color: string | null;
  // The game draws the shop from its own items; it never shows anything else.
  inGame: boolean;
  // Comes back when the server starts, so it can only be hidden.
  builtIn: boolean;
  bought: number;
}
export interface StoreCatalogue { salesDays: number; items: StoreRow[] }

// What `store/change` accepts. Fields left out stay as they are.
export interface StorePatch {
  price?: number;
  currencyType?: number;
  isActive?: boolean;
  storefront?: string;
  availableUntil?: string;
  noEnd?: boolean;
}

// One item as a person sees it: a hat, with all its colours.
export interface StoreGroup {
  key: string;
  name: string;
  kind: string;
  rows: StoreRow[];
  onSale: number;
  bought: number;
  inGame: boolean;
  changedAt: number;
}

const KINDS: Record<string, string> = {
  head: 'Hats and heads', hair: 'Hair', face: 'Faces', neck: 'Neck', torso: 'Tops', wrist: 'Wrists and hands', belt: 'Belts',
  legs: 'Legs', feet: 'Feet', accessory: 'Accessories', weapon: 'Weapon skins', consumable: 'Food and dyes', roomtemplate: 'Room templates',
};
export const kindName = (key: string) => KINDS[key] ?? key.charAt(0).toUpperCase() + key.slice(1).replace(/_/g, ' ');

// The game's own names run words together: "BikeHelmet_Hat_DarkBlue".
export const readable = (name: string) => name.replace(/_/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2').replace(/\s+/g, ' ').trim();

const SPLIT = ' — ';
export const colorName = (row: StoreRow) =>
  readable(row.color === null ? 'Plain' : row.displayName.includes(SPLIT) ? row.displayName.split(SPLIT).slice(1).join(SPLIT) : row.displayName);

export const hasEnded = (row: StoreRow) => !!row.availableUntil && Date.parse(row.availableUntil) <= Date.now();
export const isOnSale = (row: StoreRow) => row.isActive && !hasEnded(row);

export function groupStore(items: StoreRow[]): StoreGroup[] {
  const by = new Map<string, StoreRow[]>();
  for (const i of items) by.set(i.group, [...(by.get(i.group) ?? []), i]);
  return [...by].map(([key, rows]) => {
    const first = rows.find(r => r.color !== null) ?? rows[0];
    return {
      key,
      name: readable(first.color !== null ? first.displayName.split(SPLIT)[0] : first.displayName),
      kind: first.category,
      rows: rows.length > 1 ? [...rows].sort((a, b) => colorName(a).localeCompare(colorName(b))) : rows,
      onSale: rows.filter(isOnSale).length,
      bought: rows.reduce((n, r) => n + r.bought, 0),
      inGame: rows.some(r => r.inGame),
      changedAt: Math.max(...rows.map(r => Date.parse(r.updatedAt) || 0)),
    };
  });
}

// The colours that match every word typed, by the game's own name or the readable one.
export function matches(g: StoreGroup, query: string): StoreRow[] {
  const words = query.toLowerCase().split(/\s+/).filter(Boolean);
  return g.rows.filter(r => { const text = `${r.displayName} ${readable(r.displayName)}`.toLowerCase(); return words.every(w => text.includes(w)); });
}

// The value every row shares, or null when they differ.
export function shared<T>(rows: StoreRow[], of: (r: StoreRow) => T): T | null {
  const first = of(rows[0]);
  return rows.every(r => of(r) === first) ? first : null;
}

export const money = (price: number, currency: number) =>
  price === 0 ? 'Free' : `${num(price)} ${price === 1 ? currencyName(currency).replace(/s$/, '').toLowerCase() : currencyName(currency).toLowerCase()}`;

export function priceText(rows: StoreRow[]): string {
  const currency = shared(rows, r => r.currencyType);
  if (currency === null) return 'Different prices';
  const prices = rows.map(r => r.price);
  const [low, high] = [Math.min(...prices), Math.max(...prices)];
  return low === high ? money(low, currency) : `${num(low)} to ${money(high, currency)}`;
}
