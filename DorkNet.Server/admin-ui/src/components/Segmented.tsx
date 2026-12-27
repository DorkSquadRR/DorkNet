// One choice out of a few, side by side: chart ranges, history filters.
export function Segmented<T extends string>({ label, options, value, onChange, className = '' }: {
  label: string;
  options: ReadonlyArray<{ key: T; label: string }>;
  value: T;
  onChange: (key: T) => void;
  className?: string;
}) {
  return (
    <div role="group" aria-label={label} className={`flex max-w-full overflow-x-auto rounded-md border border-ink-700 bg-ink-950 ${className}`}>
      {options.map(o => (
        <button
          key={o.key}
          type="button"
          aria-pressed={o.key === value}
          onClick={() => onChange(o.key)}
          className={`whitespace-nowrap border-r border-ink-800 px-3 py-1.5 text-[13px] font-semibold leading-5 last:border-r-0 focus-visible:-outline-offset-2 ${
            o.key === value ? 'bg-tint text-tint-text' : 'text-ink-200 hover:bg-ink-850'
          }`}
        >
          {o.label}
        </button>
      ))}
    </div>
  );
}
