// Display helpers used across pages. Kept here so we render dates,
// durations, and numeric quantities the same way everywhere — a player
// table and a player detail page should not disagree about how to
// format "5 days ago".

export function relativeTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const t = new Date(iso).getTime();
  if (!Number.isFinite(t)) return '—';
  const diffSec = Math.round((Date.now() - t) / 1000);
  const abs = Math.abs(diffSec);
  if (abs < 45) return diffSec >= 0 ? 'just now' : 'in a moment';
  // How long one of each unit is, in seconds.
  const units: Array<[number, string, string]> = [
    [31_557_600, 'year', 'years'],
    [2_629_800, 'month', 'months'],
    [604_800, 'week', 'weeks'],
    [86_400, 'day', 'days'],
    [3_600, 'hour', 'hours'],
    [60, 'min', 'min'],
    [1, 'sec', 'sec'],
  ];
  const [size, one, many] = units.find(([seconds]) => abs >= seconds)!;
  const count = Math.floor(abs / size);
  const text = `${count} ${count === 1 ? one : many}`;
  return diffSec >= 0 ? `${text} ago` : `in ${text}`;
}

export function absoluteTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  if (!Number.isFinite(d.getTime())) return '—';
  return d.toLocaleString();
}

export function num(n: number | null | undefined): string {
  if (n === null || n === undefined || !Number.isFinite(n)) return '—';
  return n.toLocaleString();
}

/** "840 KB", "12.4 MB", "1.6 GB". */
export function fileSize(bytes: number): string {
  if (bytes < 1_000_000) return `${Math.max(1, Math.round(bytes / 1000)).toLocaleString()} KB`;
  return bytes < 1_000_000_000 ? `${(bytes / 1_000_000).toFixed(1)} MB` : `${(bytes / 1_000_000_000).toFixed(1)} GB`;
}

export function clip(s: string | null | undefined, max = 80): string {
  if (!s) return '';
  return s.length <= max ? s : s.slice(0, max - 1) + '…';
}

// Currency numbers as the game client defines them.
const CURRENCIES: Record<number, string> = {
  1: 'Laser Tag tickets',
  2: 'Tokens',
  100: 'Lost Skulls gold',
  101: 'Dracula silver',
  200: 'Rec Royale season 1 points',
  300: 'Room currency',
  400: 'Event points',
};
export const TOKENS = 2;

export function currencyName(type: number): string {
  return CURRENCIES[type] ?? `Currency #${type}`;
}

// The balances an admin can change or put in a gift.
export const GIVEABLE_CURRENCIES = [2, 1, 100, 101].map(value => ({ value, label: CURRENCIES[value] }));

export function shortDate(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isFinite(d.getTime()) ? d.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' }) : '—';
}

export const clock = (d: Date) => d.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });

const startOfDay = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();

/** "8:12 pm" today, "Yesterday", then "14 Aug" (with the year once it isn't this one). */
export function dayOrTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  if (!Number.isFinite(d.getTime())) return '—';
  const days = Math.round((startOfDay(new Date()) - startOfDay(d)) / 86_400_000);
  if (days === 0) return clock(d);
  if (days === 1) return 'Yesterday';
  const sameYear = d.getFullYear() === new Date().getFullYear();
  return d.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: sameYear ? undefined : 'numeric' });
}

/** The heading a list of dated rows goes under. */
export function dayHeading(iso: string): string {
  const d = new Date(iso);
  const days = Math.round((startOfDay(new Date()) - startOfDay(d)) / 86_400_000);
  if (days === 0) return 'Today';
  if (days === 1) return 'Yesterday';
  const sameYear = d.getFullYear() === new Date().getFullYear();
  return d.toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long', year: sameYear ? undefined : 'numeric' });
}

/** "2 h 14 min", "38 min", "3 days". */
export function duration(ms: number): string {
  const min = Math.max(0, Math.floor(ms / 60_000));
  if (min < 1) return 'under a minute';
  if (min < 60) return `${min} min`;
  const h = Math.floor(min / 60);
  if (h < 48) return min % 60 ? `${h} h ${min % 60} min` : `${h} h`;
  return `${Math.floor(h / 24)} days`;
}
export const since = (iso: string | null | undefined) => iso ? duration(Date.now() - new Date(iso).getTime()) : null;
