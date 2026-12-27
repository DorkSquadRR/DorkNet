import { GIVEABLE_CURRENCIES, currencyName } from '../../lib/format';

export const readPrice = (text: string): number | null => /^\d{1,8}$/.test(text.trim()) && Number(text) <= 10_000_000 ? Number(text) : null;

// An amount and what it is paid in. Text, so a half-typed or mixed price can be empty.
export function PriceFields({ price, currency, onPrice, onCurrency, mixed, autoFocus }: {
  price: string;
  currency: number;
  onPrice: (text: string) => void;
  onCurrency: (type: number) => void;
  mixed?: boolean;
  autoFocus?: boolean;
}) {
  return (
    <div className="flex gap-2">
      <input inputMode="numeric" value={price} onChange={e => onPrice(e.target.value)} aria-label="Price" placeholder={mixed ? 'Different prices' : undefined} className="input min-w-0 flex-1" data-autofocus={autoFocus || undefined} />
      <select value={currency} onChange={e => onCurrency(Number(e.target.value))} aria-label="Paid with" className="input !w-44 shrink-0">
        {!GIVEABLE_CURRENCIES.some(c => c.value === currency) && <option value={currency}>{currencyName(currency)}</option>}
        {GIVEABLE_CURRENCIES.map(c => <option key={c.value} value={c.value}>{c.label}</option>)}
      </select>
    </div>
  );
}
